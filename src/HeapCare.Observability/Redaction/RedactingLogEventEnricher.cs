using Serilog.Core;
using Serilog.Events;

namespace HeapCare.Observability.Redaction;

/// <summary>
/// Serilog enricher that masks sensitive log event properties and scrubs inline
/// credentials from string property values before sinks emit records.
/// </summary>
public sealed class RedactingLogEventEnricher : ILogEventEnricher
{
    public void Enrich(LogEvent logEvent, ILogEventPropertyFactory propertyFactory)
    {
        ArgumentNullException.ThrowIfNull(logEvent);
        ArgumentNullException.ThrowIfNull(propertyFactory);

        foreach (var property in logEvent.Properties.ToArray())
        {
            if (ObservabilityRedactor.IsSensitiveKey(property.Key))
            {
                logEvent.AddOrUpdateProperty(
                    propertyFactory.CreateProperty(property.Key, ObservabilityRedactor.RedactedValue));
                continue;
            }

            if (property.Value is ScalarValue { Value: string rawText })
            {
                var scrubbed = ObservabilityRedactor.SanitizeText(rawText, maxLength: 0);
                if (!string.Equals(rawText, scrubbed, StringComparison.Ordinal))
                {
                    logEvent.AddOrUpdateProperty(
                        propertyFactory.CreateProperty(property.Key, scrubbed));
                }
            }
        }
    }
}
