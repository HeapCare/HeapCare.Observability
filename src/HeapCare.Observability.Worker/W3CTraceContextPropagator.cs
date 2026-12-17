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
        // forward it when the W3C parser accepts it; otherwise keep the valid
        // traceparent and omit the malformed optional tracestate header.
        var traceState = activity.TraceStateString;
        if (!string.IsNullOrWhiteSpace(traceState) &&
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

        return ActivityContext.TryParse(traceParent, traceState, isRemote: true, out context);
    }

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
