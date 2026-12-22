using System.Text.Json;
using System.Text.Json.Serialization;
using HeapCare.Observability.Redaction;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace HeapCare.Observability.HealthChecks;

/// <summary>
/// Formats <see cref="HealthReport"/> and individual dependency diagnostics into
/// sanitized payloads that never expose connection strings, secrets, or stack traces.
/// </summary>
public static class HealthDiagnosticsBuilder
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = false
    };

    public static SanitizedHealthReport Build(
        HealthReport report,
        TimeProvider? timeProvider = null,
        bool includeSanitizedData = true)
    {
        ArgumentNullException.ThrowIfNull(report);

        var clock = timeProvider ?? TimeProvider.System;
        var checks = new List<SanitizedHealthCheckEntry>(report.Entries.Count);

        foreach (var (name, entry) in report.Entries.OrderBy(static pair => pair.Key, StringComparer.Ordinal))
        {
            checks.Add(BuildEntry(name, entry, includeSanitizedData));
        }

        return new SanitizedHealthReport(
            Status: report.Status.ToString(),
            TotalDurationMs: Math.Round(report.TotalDuration.TotalMilliseconds, 3),
            TimestampUtc: clock.GetUtcNow(),
            Checks: checks);
    }

    public static SanitizedHealthCheckEntry BuildEntry(
        string name,
        HealthReportEntry entry,
        bool includeSanitizedData = true)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        var sanitizedDescription = ObservabilityRedactor.SanitizeText(entry.Description);
        var errorType = entry.Exception?.GetType().Name;
        var tags = entry.Tags
            .Where(static tag => !string.IsNullOrWhiteSpace(tag) && !ObservabilityRedactor.IsSensitiveKey(tag))
            .OrderBy(static tag => tag, StringComparer.Ordinal)
            .ToArray();

        IReadOnlyDictionary<string, object?> data = includeSanitizedData
            ? ObservabilityRedactor.RedactDictionary(
                entry.Data.Select(static kvp => new KeyValuePair<string, object?>(kvp.Key, kvp.Value)))
            : new Dictionary<string, object?>(StringComparer.Ordinal);

        return new SanitizedHealthCheckEntry(
            Name: name,
            Status: entry.Status.ToString(),
            DurationMs: Math.Round(entry.Duration.TotalMilliseconds, 3),
            Description: sanitizedDescription,
            ErrorType: errorType,
            Tags: tags,
            Data: data);
    }

    public static string ToJson(SanitizedHealthReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        return JsonSerializer.Serialize(report, SerializerOptions);
    }

    public static string BuildJson(
        HealthReport report,
        TimeProvider? timeProvider = null,
        bool includeSanitizedData = true)
    {
        return ToJson(Build(report, timeProvider, includeSanitizedData));
    }
}
