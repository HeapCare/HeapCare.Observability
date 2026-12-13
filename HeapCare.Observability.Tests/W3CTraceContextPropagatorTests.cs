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
    public void Inject_RemovesStaleTraceStateWhenCurrentActivityHasNoTraceState()
    {
        var activity = new Activity("message.publish").SetIdFormat(ActivityIdFormat.W3C);
        activity.Start();

        try
        {
            var carrier = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["tracestate"] = "stale-state"
            };

            W3CTraceContextPropagator.Inject(activity, carrier);

            Assert.Equal(activity.Id, carrier["traceparent"]);
            Assert.DoesNotContain(carrier.Keys, key =>
                string.Equals(key, "tracestate", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            activity.Stop();
        }
    }

    [Fact]
    public void Inject_DoesNotPropagateMalformedTraceState()
    {
        var activity = new Activity("message.publish").SetIdFormat(ActivityIdFormat.W3C);
        activity.TraceStateString = "vendor-without-value";
        activity.Start();

        try
        {
            var carrier = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            W3CTraceContextPropagator.Inject(activity, carrier);

            Assert.Equal(activity.Id, carrier["traceparent"]);
            Assert.DoesNotContain(carrier.Keys, key =>
                string.Equals(key, "tracestate", StringComparison.OrdinalIgnoreCase));

            var nullableCarrier = carrier.Select(static header =>
                new KeyValuePair<string, string?>(header.Key, header.Value));
            Assert.True(W3CTraceContextPropagator.TryExtract(nullableCarrier, out var context));
            Assert.Equal(activity.TraceId, context.TraceId);
        }
        finally
        {
            activity.Stop();
        }
    }

    [Fact]
    public void Inject_RemovesStaleTraceHeadersForHierarchicalActivity()
    {
        var activity = new Activity("legacy.operation").SetIdFormat(ActivityIdFormat.Hierarchical);
        activity.Start();

        try
        {
            var carrier = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["traceparent"] = "stale-parent",
                ["tracestate"] = "stale-state"
            };

            W3CTraceContextPropagator.Inject(activity, carrier);

            Assert.Empty(carrier);
        }
        finally
        {
            activity.Stop();
        }
    }

    [Fact]
    public void TryExtract_ParsesW3CContextAsRemoteParent()
    {
        var parent = new Activity("message.publish").SetIdFormat(ActivityIdFormat.W3C);
        parent.Start();
        try
        {
            KeyValuePair<string, string?>[] carrier =
            [
                new("TraceParent", parent.Id),
                new("TraceState", "vendor=value")
            ];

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
        KeyValuePair<string, string?>[] carrier =
        [
            new("traceparent", traceParent)
        ];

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
    public void TryExtract_RejectsDuplicateTraceStateHeaders()
    {
        KeyValuePair<string, string?>[] carrier =
        [
            new("traceparent", "00-11111111111111111111111111111111-2222222222222222-01"),
            new("tracestate", "vendor=value"),
            new("TRACESTATE", "vendor2=value2")
        ];

        Assert.False(W3CTraceContextPropagator.TryExtract(carrier, out _));
    }

    [Fact]
    public void TryExtract_RejectsMalformedTraceState()
    {
        KeyValuePair<string, string?>[] carrier =
        [
            new("traceparent", "00-11111111111111111111111111111111-2222222222222222-01"),
            new("tracestate", "vendor-without-value")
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
            var nullableCarrier = carrier.Select(static header =>
                new KeyValuePair<string, string?>(header.Key, header.Value));

            using var consumer = W3CTraceContextPropagator.StartConsumerActivity(
                source,
                "message.consume",
                nullableCarrier);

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
