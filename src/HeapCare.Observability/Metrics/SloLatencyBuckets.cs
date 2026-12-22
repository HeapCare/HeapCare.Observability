using OpenTelemetry.Metrics;

namespace HeapCare.Observability.Metrics;

/// <summary>
/// Canonical SLO latency histogram bucket boundaries (in milliseconds) and
/// OpenTelemetry meter-provider helpers for HeapCare services.
/// </summary>
public static class SloLatencyBuckets
{
    public static readonly double[] DefaultMs =
    [
        5, 10, 25, 50, 100, 250, 500, 1000, 2500, 5000, 10000, 30000
    ];

    /// <summary>
    /// Registers the HeapCare SLO <see cref="System.Diagnostics.Metrics.Meter"/>
    /// and applies bounded histogram buckets for operation, dependency, and worker-lag latency.
    /// </summary>
    public static MeterProviderBuilder AddHeapCareSloMetrics(this MeterProviderBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.AddMeter(HeapCareSloMetrics.MeterName);

        var histogramConfig = new ExplicitBucketHistogramConfiguration
        {
            Boundaries = DefaultMs
        };

        builder.AddView(HeapCareSloMetrics.OperationDurationHistogramName, histogramConfig);
        builder.AddView(HeapCareSloMetrics.DependencyDurationHistogramName, histogramConfig);
        builder.AddView(HeapCareSloMetrics.WorkerLagHistogramName, histogramConfig);

        return builder;
    }
}
