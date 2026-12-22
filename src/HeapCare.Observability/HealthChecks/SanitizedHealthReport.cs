using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace HeapCare.Observability.HealthChecks;

/// <summary>
/// Sanitized health/readiness diagnostic report that guarantees connection strings,
/// credentials, stack traces, and PHI are redacted before serialization.
/// </summary>
public sealed record SanitizedHealthReport(
    string Status,
    double TotalDurationMs,
    DateTimeOffset TimestampUtc,
    IReadOnlyList<SanitizedHealthCheckEntry> Checks);

/// <summary>
/// Sanitized diagnostic state for a single dependency or liveness check.
/// </summary>
public sealed record SanitizedHealthCheckEntry(
    string Name,
    string Status,
    double DurationMs,
    string Description,
    string? ErrorType,
    IReadOnlyList<string> Tags,
    IReadOnlyDictionary<string, object?> Data);
