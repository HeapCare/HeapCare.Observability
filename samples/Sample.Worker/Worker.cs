using System.Diagnostics;
using System.Threading.Channels;
using HeapCare.Observability.Worker;

namespace Sample.Worker;

/// <summary>
/// Demonstrates producer-to-consumer W3C trace propagation with an in-memory
/// channel. This sample is intentionally not a durable queue or broker.
/// </summary>
public sealed class Worker : BackgroundService
{
    public const string ActivitySourceName = "HeapCare.Sample.Worker";

    private static readonly ActivitySource ActivitySource = new(ActivitySourceName);

    private readonly ILogger<Worker> _logger;
    private readonly Channel<SampleWorkItem> _workItems = Channel.CreateBounded<SampleWorkItem>(
        new BoundedChannelOptions(16)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true,
            SingleWriter = true
        });

    private long _sequence;

    public Worker(ILogger<Worker> logger)
    {
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var producer = ProduceAsync(stoppingToken);
        var consumer = ConsumeAsync(stoppingToken);

        try
        {
            await Task.WhenAll(producer, consumer);
        }
        finally
        {
            _workItems.Writer.TryComplete();
        }
    }

    private async Task ProduceAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var sequence = Interlocked.Increment(ref _sequence);

            using (var activity = ActivitySource.StartActivity(
                "sample.work-item.publish",
                ActivityKind.Producer))
            {
                activity?.SetTag("messaging.system", "in-memory-sample");
                activity?.SetTag("messaging.destination.name", "sample-work-items");
                activity?.SetTag("messaging.operation.type", "publish");

                var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                W3CTraceContextPropagator.Inject(Activity.Current, headers);

                await _workItems.Writer.WriteAsync(
                    new SampleWorkItem(sequence, headers),
                    stoppingToken);
            }

            _logger.LogInformation("Queued synthetic work item {Sequence}", sequence);
            await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
        }
    }

    private async Task ConsumeAsync(CancellationToken stoppingToken)
    {
        await foreach (var item in _workItems.Reader.ReadAllAsync(stoppingToken))
        {
            var headers = item.Headers.Select(static header =>
                new KeyValuePair<string, string?>(header.Key, header.Value));

            using var activity = W3CTraceContextPropagator.StartConsumerActivity(
                ActivitySource,
                "sample.work-item.process",
                headers);

            activity?.SetTag("messaging.system", "in-memory-sample");
            activity?.SetTag("messaging.destination.name", "sample-work-items");
            activity?.SetTag("messaging.operation.type", "process");
            activity?.SetTag("messaging.message.id", item.Sequence.ToString());

            _logger.LogInformation("Processed synthetic work item {Sequence}", item.Sequence);
            await Task.Delay(TimeSpan.FromMilliseconds(250), stoppingToken);
        }
    }

    private sealed record SampleWorkItem(
        long Sequence,
        IReadOnlyDictionary<string, string> Headers);
}
