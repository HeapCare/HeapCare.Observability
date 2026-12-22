using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using HeapCare.Observability.Redaction;

namespace HeapCare.Observability.Metrics;

/// <summary>
/// Structured domain and SLO telemetry instruments for HeapCare APIs and workers.
/// All extra dimensions are filtered through <see cref="ObservabilityRedactor"/> to
/// guarantee PHI and secrets never enter metric labels.
/// </summary>
public sealed class HeapCareSloMetrics : IDisposable
{
    public const string MeterName = "HeapCare.Observability.Slo";
    public const string MeterVersion = "1.0.0";

    public const string OperationsCounterName = "heapcare.slo.operations.total";
    public const string OperationDurationHistogramName = "heapcare.slo.operation.duration_ms";
    public const string DependencyFailuresCounterName = "heapcare.slo.dependency.failures.total";
    public const string DependencyDurationHistogramName = "heapcare.slo.dependency.duration_ms";
    public const string WorkerLagHistogramName = "heapcare.slo.worker.lag_ms";
    public const string WorkerLatestLagGaugeName = "heapcare.slo.worker.latest_lag_ms";
    public const string BackupChecksCounterName = "heapcare.slo.dr.backup_check.total";
    public const string BackupCheckHealthyGaugeName = "heapcare.slo.dr.backup_check.healthy";
    public const string BackupAgeSecondsGaugeName = "heapcare.slo.dr.backup_age_seconds";

    private readonly Meter _meter;
    private readonly bool _ownsMeter;
    private readonly Counter<long> _operationsCounter;
    private readonly Histogram<double> _operationDurationHistogram;
    private readonly Counter<long> _dependencyFailuresCounter;
    private readonly Histogram<double> _dependencyDurationHistogram;
    private readonly Histogram<double> _workerLagHistogram;
    private readonly Counter<long> _backupChecksCounter;

    private readonly ConcurrentDictionary<(string Worker, string Queue), double> _latestWorkerLagMs = new();
    private readonly ConcurrentDictionary<string, BackupCheckSnapshot> _latestBackupStatus = new(StringComparer.Ordinal);

    public HeapCareSloMetrics(IMeterFactory? meterFactory = null)
    {
        if (meterFactory is not null)
        {
            _meter = meterFactory.Create(MeterName, MeterVersion);
            _ownsMeter = false;
        }
        else
        {
            _meter = new Meter(MeterName, MeterVersion);
            _ownsMeter = true;
        }

        _operationsCounter = _meter.CreateCounter<long>(
            OperationsCounterName,
            unit: "{operation}",
            description: "Total HeapCare business operations by domain, operation, and outcome.");

        _operationDurationHistogram = _meter.CreateHistogram<double>(
            OperationDurationHistogramName,
            unit: "ms",
            description: "Latency distribution of HeapCare business operations in milliseconds.");

        _dependencyFailuresCounter = _meter.CreateCounter<long>(
            DependencyFailuresCounterName,
            unit: "{failure}",
            description: "Dependency and external integration failures by dependency, operation, and error category.");

        _dependencyDurationHistogram = _meter.CreateHistogram<double>(
            DependencyDurationHistogramName,
            unit: "ms",
            description: "Dependency and external integration call duration in milliseconds.");

        _workerLagHistogram = _meter.CreateHistogram<double>(
            WorkerLagHistogramName,
            unit: "ms",
            description: "Background worker queue/schedule processing lag in milliseconds.");

        _meter.CreateObservableGauge(
            WorkerLatestLagGaugeName,
            ObserveWorkerLagMeasurements,
            unit: "ms",
            description: "Most recently observed lag per worker and queue.");

        _backupChecksCounter = _meter.CreateCounter<long>(
            BackupChecksCounterName,
            unit: "{check}",
            description: "Backup and disaster-recovery verification outcomes.");

        _meter.CreateObservableGauge(
            BackupCheckHealthyGaugeName,
            ObserveBackupHealthMeasurements,
            unit: "{status}",
            description: "Latest backup/DR verification health indicator (1=healthy, 0=unhealthy).");

        _meter.CreateObservableGauge(
            BackupAgeSecondsGaugeName,
            ObserveBackupAgeMeasurements,
            unit: "s",
            description: "Age in seconds of the most recently verified backup by check type.");
    }

    public void RecordOperation(
        string domain,
        string operation,
        string outcome,
        double durationMs,
        IEnumerable<KeyValuePair<string, object?>>? extraTags = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(domain);
        ArgumentException.ThrowIfNullOrWhiteSpace(operation);
        ArgumentException.ThrowIfNullOrWhiteSpace(outcome);

        var clampedDuration = Math.Max(0d, durationMs);
        var tags = ObservabilityRedactor.BuildSafeTagList(
            [
                new KeyValuePair<string, object?>("domain", domain),
                new KeyValuePair<string, object?>("operation", operation),
                new KeyValuePair<string, object?>("outcome", outcome)
            ],
            extraTags);

        _operationsCounter.Add(1, tags);
        _operationDurationHistogram.Record(clampedDuration, tags);
    }

    /// <summary>
    /// Starts a timed business operation scope that automatically records duration and
    /// outcome metrics upon disposal.
    /// </summary>
    public OperationScope StartOperation(
        string domain,
        string operation,
        IEnumerable<KeyValuePair<string, object?>>? extraTags = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(domain);
        ArgumentException.ThrowIfNullOrWhiteSpace(operation);

        var safeExtraTags = ObservabilityRedactor.SanitizeTags(extraTags);
        return new OperationScope(this, domain, operation, safeExtraTags);
    }

    public void RecordDependencyCall(
        string dependency,
        string operation,
        bool succeeded,
        double durationMs,
        string? errorCategory = null,
        IEnumerable<KeyValuePair<string, object?>>? extraTags = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dependency);
        ArgumentException.ThrowIfNullOrWhiteSpace(operation);

        var outcome = succeeded ? "success" : "failure";
        var clampedDuration = Math.Max(0d, durationMs);

        var durationTags = ObservabilityRedactor.BuildSafeTagList(
            [
                new KeyValuePair<string, object?>("dependency", dependency),
                new KeyValuePair<string, object?>("operation", operation),
                new KeyValuePair<string, object?>("outcome", outcome)
            ],
            extraTags);

        _dependencyDurationHistogram.Record(clampedDuration, durationTags);

        if (!succeeded)
        {
            var category = string.IsNullOrWhiteSpace(errorCategory) ? "unexpected" : errorCategory;
            var failureTags = ObservabilityRedactor.BuildSafeTagList(
                [
                    new KeyValuePair<string, object?>("dependency", dependency),
                    new KeyValuePair<string, object?>("operation", operation),
                    new KeyValuePair<string, object?>("error_category", category)
                ],
                extraTags);

            _dependencyFailuresCounter.Add(1, failureTags);
        }
    }

    public void RecordWorkerLag(
        string workerName,
        string queueName,
        double lagMs,
        IEnumerable<KeyValuePair<string, object?>>? extraTags = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workerName);
        ArgumentException.ThrowIfNullOrWhiteSpace(queueName);

        var clampedLag = Math.Max(0d, lagMs);
        _latestWorkerLagMs[(workerName, queueName)] = clampedLag;

        var tags = ObservabilityRedactor.BuildSafeTagList(
            [
                new KeyValuePair<string, object?>("worker", workerName),
                new KeyValuePair<string, object?>("queue", queueName)
            ],
            extraTags);

        _workerLagHistogram.Record(clampedLag, tags);
    }

    public void RecordBackupCheckStatus(
        string checkType,
        bool healthy,
        double? backupAgeSeconds = null,
        IEnumerable<KeyValuePair<string, object?>>? extraTags = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(checkType);

        var outcome = healthy ? "passed" : "failed";
        var clampedAge = backupAgeSeconds.HasValue ? Math.Max(0d, backupAgeSeconds.Value) : (double?)null;

        _latestBackupStatus[checkType] = new BackupCheckSnapshot(healthy, clampedAge);

        var tags = ObservabilityRedactor.BuildSafeTagList(
            [
                new KeyValuePair<string, object?>("check_type", checkType),
                new KeyValuePair<string, object?>("outcome", outcome)
            ],
            extraTags);

        _backupChecksCounter.Add(1, tags);
    }

    private IEnumerable<Measurement<double>> ObserveWorkerLagMeasurements()
    {
        foreach (var entry in _latestWorkerLagMs)
        {
            yield return new Measurement<double>(
                entry.Value,
                new KeyValuePair<string, object?>("worker", entry.Key.Worker),
                new KeyValuePair<string, object?>("queue", entry.Key.Queue));
        }
    }

    private IEnumerable<Measurement<int>> ObserveBackupHealthMeasurements()
    {
        foreach (var entry in _latestBackupStatus)
        {
            yield return new Measurement<int>(
                entry.Value.Healthy ? 1 : 0,
                new KeyValuePair<string, object?>("check_type", entry.Key));
        }
    }

    private IEnumerable<Measurement<double>> ObserveBackupAgeMeasurements()
    {
        foreach (var entry in _latestBackupStatus)
        {
            if (entry.Value.BackupAgeSeconds.HasValue)
            {
                yield return new Measurement<double>(
                    entry.Value.BackupAgeSeconds.Value,
                    new KeyValuePair<string, object?>("check_type", entry.Key));
            }
        }
    }

    public void Dispose()
    {
        if (_ownsMeter)
        {
            _meter.Dispose();
        }
    }

    private sealed record BackupCheckSnapshot(bool Healthy, double? BackupAgeSeconds);

    public sealed class OperationScope : IDisposable
    {
        private readonly HeapCareSloMetrics _metrics;
        private readonly string _domain;
        private readonly string _operation;
        private readonly IReadOnlyList<KeyValuePair<string, object?>> _extraTags;
        private readonly long _startTimestamp;
        private string _outcome = "success";
        private int _completed;

        internal OperationScope(
            HeapCareSloMetrics metrics,
            string domain,
            string operation,
            IReadOnlyList<KeyValuePair<string, object?>> extraTags)
        {
            _metrics = metrics;
            _domain = domain;
            _operation = operation;
            _extraTags = extraTags;
            _startTimestamp = Stopwatch.GetTimestamp();
        }

        public void SetOutcome(string outcome)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(outcome);
            _outcome = outcome;
        }

        public void MarkFailed(string outcome = "failure") => SetOutcome(outcome);

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _completed, 1) != 0)
            {
                return;
            }

            var elapsedMs = Stopwatch.GetElapsedTime(_startTimestamp).TotalMilliseconds;
            _metrics.RecordOperation(_domain, _operation, _outcome, elapsedMs, _extraTags);
        }
    }
}
