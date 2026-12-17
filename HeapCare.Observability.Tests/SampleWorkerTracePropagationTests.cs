using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Moq;
using SampleWorker = global::Sample.Worker.Worker;

namespace HeapCare.Observability.Tests;

public sealed class SampleWorkerTracePropagationTests
{
    [Fact]
    public async Task Worker_PropagatesTraceContextAndMessagingTagsFromProducerToConsumer()
    {
        var stoppedActivities = new ConcurrentDictionary<string, ActivitySnapshot>(StringComparer.Ordinal);
        var consumerActivityStopped = new TaskCompletionSource<ActivitySnapshot>(
            TaskCreationOptions.RunContinuationsAsynchronously);

        using var listener = new ActivityListener
        {
            ShouldListenTo = source => string.Equals(
                source.Name,
                SampleWorker.ActivitySourceName,
                StringComparison.Ordinal),
            Sample = (ref ActivityCreationOptions<ActivityContext> _) =>
                ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity =>
            {
                var snapshot = new ActivitySnapshot(
                    activity.TraceId,
                    activity.SpanId,
                    activity.ParentSpanId,
                    activity.Kind,
                    activity.OperationName,
                    activity.Tags.ToDictionary(
                        static tag => tag.Key,
                        static tag => tag.Value ?? string.Empty,
                        StringComparer.Ordinal));

                stoppedActivities[activity.OperationName] = snapshot;

                if (activity.OperationName == "sample.work-item.process")
                {
                    consumerActivityStopped.TrySetResult(snapshot);
                }
            }
        };
        ActivitySource.AddActivityListener(listener);

        var worker = new SampleWorker(new Mock<ILogger<SampleWorker>>().Object);
        await worker.StartAsync(CancellationToken.None);

        try
        {
            var consumer = await consumerActivityStopped.Task.WaitAsync(TimeSpan.FromSeconds(5));

            Assert.True(stoppedActivities.TryGetValue("sample.work-item.publish", out var producer));
            Assert.Equal(ActivityKind.Producer, producer!.Kind);
            Assert.Equal("sample.work-item.publish", producer.OperationName);
            Assert.Equal(ActivityKind.Consumer, consumer.Kind);
            Assert.Equal("sample.work-item.process", consumer.OperationName);
            Assert.Equal(producer.TraceId, consumer.TraceId);
            Assert.Equal(producer.SpanId, consumer.ParentSpanId);

            Assert.Equal("in-memory-sample", producer.Tags["messaging.system"]);
            Assert.Equal("sample-work-items", producer.Tags["messaging.destination.name"]);
            Assert.Equal("publish", producer.Tags["messaging.operation.type"]);

            Assert.Equal("in-memory-sample", consumer.Tags["messaging.system"]);
            Assert.Equal("sample-work-items", consumer.Tags["messaging.destination.name"]);
            Assert.Equal("process", consumer.Tags["messaging.operation.type"]);
            Assert.True(consumer.Tags.ContainsKey("messaging.message.id"));

            Assert.DoesNotContain(consumer.Tags.Keys, key =>
                key.Contains("patient", StringComparison.OrdinalIgnoreCase) ||
                key.Contains("tenant", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            await worker.StopAsync(CancellationToken.None);
        }
    }

    private sealed record ActivitySnapshot(
        ActivityTraceId TraceId,
        ActivitySpanId SpanId,
        ActivitySpanId ParentSpanId,
        ActivityKind Kind,
        string OperationName,
        IReadOnlyDictionary<string, string> Tags);
}
