using System.Diagnostics;
using HeapCare.Observability.Redaction;

namespace HeapCare.Observability.Tracing;

/// <summary>
/// Helpers for creating spans and recording tags/exceptions without leaking
/// PHI, tokens, or connection-string credentials into trace attributes.
/// </summary>
public static class TraceActivityHelper
{
    public static Activity? StartSafeActivity(
        ActivitySource activitySource,
        string operationName,
        ActivityKind kind = ActivityKind.Internal,
        IEnumerable<KeyValuePair<string, object?>>? tags = null)
    {
        ArgumentNullException.ThrowIfNull(activitySource);
        ArgumentException.ThrowIfNullOrWhiteSpace(operationName);

        var activity = activitySource.StartActivity(operationName, kind);
        if (activity is not null && tags is not null)
        {
            activity.SetSafeTags(tags);
        }

        return activity;
    }

    public static void SetSafeTags(
        this Activity? activity,
        IEnumerable<KeyValuePair<string, object?>>? tags)
    {
        if (activity is null || tags is null)
        {
            return;
        }

        foreach (var pair in ObservabilityRedactor.SanitizeTags(tags))
        {
            activity.SetTag(pair.Key, pair.Value);
        }
    }

    public static void SetSafeTag(this Activity? activity, string key, object? value)
    {
        if (activity is null || string.IsNullOrWhiteSpace(key) || ObservabilityRedactor.IsSensitiveKey(key))
        {
            return;
        }

        activity.SetTag(key, ObservabilityRedactor.SanitizeValue(key, value));
    }

    /// <summary>
    /// Marks the span as errored using only the exception type name (never raw
    /// exception message payloads that could carry credentials or PHI).
    /// </summary>
    public static void RecordSafeException(this Activity? activity, Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);

        if (activity is null)
        {
            return;
        }

        var errorType = exception.GetType().FullName ?? exception.GetType().Name;
        activity.SetTag("error.type", errorType);
        activity.SetStatus(ActivityStatusCode.Error, errorType);
    }
}
