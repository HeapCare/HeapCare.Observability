using System.Diagnostics;
using HeapCare.Observability.Enrichers;
using Serilog;
using Serilog.Core;
using Serilog.Events;

namespace HeapCare.Observability.Tests;

public sealed class ActivityTraceEnricherTests
{
    [Fact]
    public void Enrich_Adds_W3C_Trace_And_Span_Identifiers_From_Current_Activity()
    {
        var sink = new CollectingSink();
        using var logger = new LoggerConfiguration()
            .Enrich.With<ActivityTraceEnricher>()
            .WriteTo.Sink(sink)
            .CreateLogger();

        var parent = new Activity("http.request").SetIdFormat(ActivityIdFormat.W3C);
        parent.Start();
        try
        {
            var parentId = parent.Id ?? throw new InvalidOperationException(
                "Starting a W3C activity must produce a parent ID.");
            var child = new Activity("db.query").SetIdFormat(ActivityIdFormat.W3C);
            child.SetParentId(parentId);
            child.Start();
            try
            {
                logger.Information("Synthetic database operation completed");

                var properties = Assert.IsType<LogEvent>(sink.LastEvent).Properties;
                Assert.Equal(parent.TraceId.ToHexString(), GetString(properties, ActivityTraceEnricher.TraceIdPropertyName));
                Assert.Equal(child.SpanId.ToHexString(), GetString(properties, ActivityTraceEnricher.SpanIdPropertyName));
                Assert.Equal(parent.SpanId.ToHexString(), GetString(properties, ActivityTraceEnricher.ParentSpanIdPropertyName));
                Assert.Equal(child.ActivityTraceFlags.ToString(), GetString(properties, ActivityTraceEnricher.TraceFlagsPropertyName));
            }
            finally
            {
                child.Stop();
            }
        }
        finally
        {
            parent.Stop();
        }
    }

    [Fact]
    public void Enrich_Does_Not_Add_Trace_Properties_When_No_W3C_Activity_Is_Current()
    {
        var previousActivity = Activity.Current;
        Activity.Current = null;
        try
        {
            var sink = new CollectingSink();
            using var logger = new LoggerConfiguration()
                .Enrich.With<ActivityTraceEnricher>()
                .WriteTo.Sink(sink)
                .CreateLogger();

            logger.Information("Background event without an active trace");

            var properties = Assert.IsType<LogEvent>(sink.LastEvent).Properties;
            Assert.DoesNotContain(ActivityTraceEnricher.TraceIdPropertyName, properties.Keys);
            Assert.DoesNotContain(ActivityTraceEnricher.SpanIdPropertyName, properties.Keys);
            Assert.DoesNotContain(ActivityTraceEnricher.ParentSpanIdPropertyName, properties.Keys);
            Assert.DoesNotContain(ActivityTraceEnricher.TraceFlagsPropertyName, properties.Keys);
        }
        finally
        {
            Activity.Current = previousActivity;
        }
    }

    [Fact]
    public void Enrich_Uses_The_Current_Activity_For_Each_Event()
    {
        var sink = new CollectingSink();
        using var logger = new LoggerConfiguration()
            .Enrich.With<ActivityTraceEnricher>()
            .WriteTo.Sink(sink)
            .CreateLogger();

        var first = new Activity("first.request").SetIdFormat(ActivityIdFormat.W3C);
        first.Start();
        try
        {
            logger.Information("First request");
        }
        finally
        {
            first.Stop();
        }

        var second = new Activity("second.request").SetIdFormat(ActivityIdFormat.W3C);
        second.Start();
        try
        {
            logger.Information("Second request");
        }
        finally
        {
            second.Stop();
        }

        Assert.Equal(2, sink.Events.Count);
        Assert.Equal(first.TraceId.ToHexString(), GetString(sink.Events[0].Properties, ActivityTraceEnricher.TraceIdPropertyName));
        Assert.Equal(second.TraceId.ToHexString(), GetString(sink.Events[1].Properties, ActivityTraceEnricher.TraceIdPropertyName));
        Assert.NotEqual(
            GetString(sink.Events[0].Properties, ActivityTraceEnricher.SpanIdPropertyName),
            GetString(sink.Events[1].Properties, ActivityTraceEnricher.SpanIdPropertyName));
    }

    private static string GetString(IReadOnlyDictionary<string, LogEventPropertyValue> properties, string name)
    {
        var value = Assert.IsType<ScalarValue>(properties[name]).Value;
        return Assert.IsType<string>(value);
    }

    private sealed class CollectingSink : ILogEventSink
    {
        public List<LogEvent> Events { get; } = [];
        public LogEvent? LastEvent => Events.LastOrDefault();

        public void Emit(LogEvent logEvent) => Events.Add(logEvent);
    }
}
