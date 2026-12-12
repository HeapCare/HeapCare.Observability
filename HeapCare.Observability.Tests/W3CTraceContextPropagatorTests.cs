using System.Diagnostics;
using HeapCare.Observability.Worker;

namespace HeapCare.Observability.Tests;

public sealed class W3CTraceContextPropagatorTests
{
    [Fact]
    public void Inject_ReplacesExistingHeadersWithCurrentW3CContext_AndDoesNotCopyBaggage()
    {
        var activity = new Activity("message.publish").SetIdFormat(ActivityIdFormat.W3C);
        activity.TraceStateString = "vendor=value";
        activity.AddBaggage("patientId", "must-not-propagate");
        activity.Start();

        try
        {
            var carrier = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["TRACEPARENT"] = "stale-parent",
                ["tracestate"] = "stale-state",
                ["other-header"] = "preserved"
            };

            W3CTraceContextPropagator.Inject(activity, carrier);

            Assert.Equal(activity.Id, carrier["traceparent"]);
            Assert.Equal("vendor=value", carrier["tracestate"]);
            Assert.Equal("preserved", carrier["other-header"]);
            Assert.DoesNotContain(carrier.Keys, key =>
                string.Equals(key, "baggage", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain("patientId", string.Join(";", carrier.Values), StringComparison.Ordinal);
        }
        finally
        {
            activity.Stop();
        }
    }

    [Fact]
    public void Inject_RemovesStaleTraceHeadersWhenNoValidW3CActivityExists()
    {
        var carrier = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["TraceParent"] = "stale-parent",
            ["TraceState"] = "stale-state",
            ["other-header"] = "preserved"
        };

        W3CTraceContextPropagator.Inject(null, carrier);

        Assert.DoesNotContain(carrier.Keys, key =>
            string.Equals(key, "traceparent", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(carrier.Keys, key =>
            string.Equals(key, "tracestate", StringComparison.OrdinalIgnoreCase));
        Assert.Equal("preserved", carrier["other-header"]);
    }

    [Fact]
    public void TryExtract_ParsesW3CContextAsRemoteParent()
    {
        var parent = new Activity("message.publish").SetIdFormat(ActivityIdFormat.W3C);
        parent.Start();
        try
        {
            var carrier = new Dictionary<string, string>
            {
                ["TraceParent"] = parent.Id!,
                ["TraceState"] = "vendor=value"
            };

            Assert.True(W3CTraceContextPropagator.TryExtract(carrier, out var context));
            Assert.Equal(parent.TraceId, context.TraceId);
            Assert.Equal(parent.SpanId, context.SpanId);
            Assert.Equal("vendor=value", context.TraceState);
            Assert.True(context.IsRemote);
        }
        finally
        {
            parent.Stop();
        }
    }

    [Theory]
    [InlineData("not-a-trace")]
    [InlineData("")]
    public void TryExtract_RejectsMalformedOrEmptyTraceParent(string traceParent)
    {
        var carrier = new Dictionary<string, string>
        {
            ["traceparent"] = traceParent
        };

        Assert.False(W3CTraceContextPropagator.TryExtract(carrier, out _));
    }

    [Fact]
    public void TryExtract_RejectsDuplicateTraceHeaders()
    {
        KeyValuePair<string, string?>[] carrier =
        [
            new("traceparent", "00-11111111111111111111111111111111-2222222222222222-01"),
            new("TRACEPARENT", "00-33333333333333333333333333333333-4444444444444444-01")
        ];

        Assert.False(W3CTraceContextPropagator.TryExtract(carrier, out _));
    }

    [Fact]
    public void StartConsumerActivity_UsesExtractedRemoteContextAsParent()
    {
        const string sourceName = "HeapCare.Observability.Worker.Tests";
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == sourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded
        };
        ActivitySource.AddActivityListener(listener);

        using var source = new ActivitySource(sourceName);
        var producer = new Activity("message.publish").SetIdFormat(ActivityIdFormat.W3C);
        producer.Start();

        try
        {
            var carrier = new Dictionary<string, string>();
            W3CTraceContextPropagator.Inject(producer, carrier);

            using var consumer = W3CTraceContextPropagator.StartConsumerActivity(
                source,
                "message.consume",
                carrier);

            Assert.NotNull(consumer);
            Assert.Equal(ActivityKind.Consumer, consumer!.Kind);
            Assert.Equal(producer.TraceId, consumer.TraceId);
            Assert.Equal(producer.SpanId, consumer.ParentSpanId);
        }
        finally
        {
            producer.Stop();
        }
    }
}
