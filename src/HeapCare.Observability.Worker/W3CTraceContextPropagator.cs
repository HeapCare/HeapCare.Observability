using System.Diagnostics;

namespace HeapCare.Observability.Worker;

/// <summary>
/// Injects and extracts the W3C trace context at background-worker and message
/// boundaries. Trace context is diagnostic metadata and must never be used for
/// identity, tenant selection, authorization or patient matching.
/// </summary>
public static class W3CTraceContextPropagator
{
    public const string TraceParentHeaderName = "traceparent";
    public const string TraceStateHeaderName = "tracestate";

    /// <summary>
    /// Writes the current W3C activity context to a message/header carrier.
    /// Existing trace headers are replaced. If there is no valid W3C activity,
    /// stale trace headers are removed instead of being forwarded.
    /// Baggage is intentionally not propagated.
    /// </summary>
    public static void Inject(Activity? activity, IDictionary<string, string> carrier)
    {
        ArgumentNullException.ThrowIfNull(carrier);

        RemoveHeader(carrier, TraceParentHeaderName);
        RemoveHeader(carrier, TraceStateHeaderName);

        var traceParent = activity?.Id;
        if (activity is null ||
            activity.IdFormat != ActivityIdFormat.W3C ||
            activity.TraceId == default ||
            activity.SpanId == default ||
            string.IsNullOrWhiteSpace(traceParent))
        {
            return;
        }

        carrier[TraceParentHeaderName] = traceParent;

        // Activity.TraceStateString can be assigned by application code. Only
        // forward it when both W3C tracestate syntax and the runtime parser accept
        // it; otherwise keep the valid traceparent and omit malformed tracestate.
        var traceState = activity.TraceStateString;
        if (!string.IsNullOrWhiteSpace(traceState) &&
            IsValidTraceState(traceState) &&
            ActivityContext.TryParse(traceParent, traceState, isRemote: false, out _))
        {
            carrier[TraceStateHeaderName] = traceState;
        }
    }

    /// <summary>
    /// Attempts to parse a remote W3C parent context from a message/header carrier.
    /// Duplicate or malformed trace headers fail closed.
    /// </summary>
    public static bool TryExtract(
        IEnumerable<KeyValuePair<string, string?>> carrier,
        out ActivityContext context)
    {
        ArgumentNullException.ThrowIfNull(carrier);

        string? traceParent = null;
        string? traceState = null;
        var foundTraceParent = false;
        var foundTraceState = false;

        foreach (var header in carrier)
        {
            if (string.Equals(header.Key, TraceParentHeaderName, StringComparison.OrdinalIgnoreCase))
            {
                if (foundTraceParent)
                {
                    context = default;
                    return false;
                }

                foundTraceParent = true;
                traceParent = header.Value;
            }
            else if (string.Equals(header.Key, TraceStateHeaderName, StringComparison.OrdinalIgnoreCase))
            {
                if (foundTraceState)
                {
                    context = default;
                    return false;
                }

                foundTraceState = true;
                traceState = header.Value;
            }
        }

        if (!foundTraceParent || string.IsNullOrWhiteSpace(traceParent))
        {
            context = default;
            return false;
        }

        if (foundTraceState && (string.IsNullOrWhiteSpace(traceState) || !IsValidTraceState(traceState)))
        {
            context = default;
            return false;
        }

        return ActivityContext.TryParse(traceParent, traceState, isRemote: true, out context);
    }

    private static bool IsValidTraceState(string traceState)
    {
        if (traceState.Length > 512)
        {
            return false;
        }

        var members = traceState.Split(',');
        if (members.Length > 32)
        {
            return false;
        }

        var seenKeys = new HashSet<string>(StringComparer.Ordinal);
        var hasMember = false;

        foreach (var rawMember in members)
        {
            var member = rawMember.Trim(' ', '\t');
            if (member.Length == 0)
            {
                return false;
            }

            var equalsIndex = member.IndexOf('=');
            if (equalsIndex <= 0 || equalsIndex != member.LastIndexOf('='))
            {
                return false;
            }

            var key = member[..equalsIndex];
            var value = member[(equalsIndex + 1)..];
            if (!IsValidTraceStateKey(key) || !IsValidTraceStateValue(value))
            {
                return false;
            }

            if (!seenKeys.Add(key))
            {
                return false;
            }

            hasMember = true;
        }

        return hasMember;
    }

    private static bool IsValidTraceStateKey(string key)
    {
        if (key.Length is 0 or > 256)
        {
            return false;
        }

        var atIndex = key.IndexOf('@');
        if (atIndex < 0)
        {
            return IsLowerAlpha(key[0]) && key.All(IsValidKeyChar);
        }

        if (atIndex != key.LastIndexOf('@') || atIndex == 0 || atIndex == key.Length - 1)
        {
            return false;
        }

        var tenant = key[..atIndex];
        var system = key[(atIndex + 1)..];
        if (tenant.Length > 241 || system.Length > 14)
        {
            return false;
        }

        return (IsLowerAlpha(tenant[0]) || IsDigit(tenant[0])) &&
               tenant.All(IsValidKeyChar) &&
               IsLowerAlpha(system[0]) &&
               system.All(IsValidKeyChar);
    }

    private static bool IsValidTraceStateValue(string value)
    {
        if (value.Length is 0 or > 256)
        {
            return false;
        }

        for (var i = 0; i < value.Length; i++)
        {
            var ch = value[i];
            if (ch < 0x20 || ch > 0x7e || ch is ',' or '=')
            {
                return false;
            }

            if (i == value.Length - 1 && ch == ' ')
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsLowerAlpha(char ch) => ch is >= 'a' and <= 'z';
    private static bool IsDigit(char ch) => ch is >= '0' and <= '9';
    private static bool IsValidKeyChar(char ch) =>
        IsLowerAlpha(ch) || IsDigit(ch) || ch is '_' or '-' or '*' or '/';

    /// <summary>
    /// Starts a consumer activity. A valid extracted remote W3C context is used as
    /// the parent; otherwise the ActivitySource applies its normal ambient/root
    /// parent behavior. The caller owns and must stop/dispose the returned activity.
    /// </summary>
    public static Activity? StartConsumerActivity(
        ActivitySource activitySource,
        string operationName,
        IEnumerable<KeyValuePair<string, string?>> carrier)
    {
        ArgumentNullException.ThrowIfNull(activitySource);
        ArgumentException.ThrowIfNullOrWhiteSpace(operationName);
        ArgumentNullException.ThrowIfNull(carrier);

        return TryExtract(carrier, out var parentContext)
            ? activitySource.StartActivity(operationName, ActivityKind.Consumer, parentContext)
            : activitySource.StartActivity(operationName, ActivityKind.Consumer);
    }

    private static void RemoveHeader(IDictionary<string, string> carrier, string name)
    {
        var matchingKeys = carrier.Keys
            .Where(key => string.Equals(key, name, StringComparison.OrdinalIgnoreCase))
            .ToArray();

        foreach (var key in matchingKeys)
        {
            carrier.Remove(key);
        }
    }
}
