using System.Diagnostics;
using Serilog.Core;
using Serilog.Events;

namespace HeapCare.Observability.Enrichers;

/// <summary>
/// Adds the active W3C trace context to each Serilog event without creating
/// a new activity or copying request payloads into logs.
/// </summary>
public sealed class ActivityTraceEnricher : ILogEventEnricher
{
    public const string TraceIdPropertyName = "TraceId";
    public const string SpanIdPropertyName = "SpanId";
    public const string ParentSpanIdPropertyName = "ParentSpanId";
    public const string TraceFlagsPropertyName = "TraceFlags";

    public void Enrich(LogEvent logEvent, ILogEventPropertyFactory propertyFactory)
    {
        ArgumentNullException.ThrowIfNull(logEvent);
        ArgumentNullException.ThrowIfNull(propertyFactory);

        var activity = Activity.Current;
        if (activity is null ||
            activity.IdFormat != ActivityIdFormat.W3C ||
            activity.TraceId == default ||
            activity.SpanId == default)
        {
            return;
        }

        logEvent.AddOrUpdateProperty(
            propertyFactory.CreateProperty(TraceIdPropertyName, activity.TraceId.ToHexString()));
        logEvent.AddOrUpdateProperty(
            propertyFactory.CreateProperty(SpanIdPropertyName, activity.SpanId.ToHexString()));

        if (activity.ParentSpanId != default)
        {
            logEvent.AddOrUpdateProperty(
                propertyFactory.CreateProperty(ParentSpanIdPropertyName, activity.ParentSpanId.ToHexString()));
        }

        logEvent.AddOrUpdateProperty(
            propertyFactory.CreateProperty(TraceFlagsPropertyName, activity.ActivityTraceFlags.ToString()));
    }
}
