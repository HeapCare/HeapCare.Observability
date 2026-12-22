using HeapCare.Observability.HealthChecks;
using HeapCare.Observability.Metrics;
using HeapCare.Observability.Redaction;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Xunit;

namespace HeapCare.Observability.Tests;

public sealed class ObservabilityM36Tests
{
    [Fact]
    public void ObservabilityRedactor_RedactsSensitiveKeysAndMessages()
    {
        Assert.True(ObservabilityRedactor.IsSensitiveKey("patient_mrn"));
        Assert.True(ObservabilityRedactor.IsSensitiveKey("access_token"));
        Assert.False(ObservabilityRedactor.IsSensitiveKey("hospital_id"));

        var redacted = ObservabilityRedactor.RedactDictionary(new Dictionary<string, object?>
        {
            ["hospital_id"] = "hosp-1",
            ["patient_dob"] = "1990-01-01",
            ["secret_key"] = "top-secret"
        });

        Assert.Equal("hosp-1", redacted["hospital_id"]);
        Assert.Equal(ObservabilityRedactor.RedactedValue, redacted["patient_dob"]);
        Assert.Equal(ObservabilityRedactor.RedactedValue, redacted["secret_key"]);
    }

    [Fact]
    public void HealthDiagnosticsBuilder_SanitizesHealthReportData()
    {
        var report = new HealthReport(
            new Dictionary<string, HealthReportEntry>
            {
                ["postgres"] = new HealthReportEntry(
                    HealthStatus.Healthy,
                    "Connected ok",
                    TimeSpan.FromMilliseconds(12.34),
                    exception: null,
                    data: new Dictionary<string, object>
                    {
                        ["database"] = "heapcare",
                        ["password"] = "do-not-leak"
                    })
            },
            TimeSpan.FromMilliseconds(15));

        var sanitized = HealthDiagnosticsBuilder.Build(report);
        var pg = Assert.Single(sanitized.Checks);
        Assert.Equal("Healthy", pg.Status);
        Assert.Equal("heapcare", pg.Data["database"]?.ToString());
        Assert.Equal(ObservabilityRedactor.RedactedValue, pg.Data["password"]?.ToString());
    }

    [Fact]
    public void HeapCareSloMetrics_InitializesMeterWithoutThrowing()
    {
        using var metrics = new HeapCareSloMetrics();
        Assert.Equal("HeapCare.Observability.Slo", HeapCareSloMetrics.MeterName);
    }
}
