using HeapCare.Observability.Extensions;
using OpenTelemetry.Trace;
using Sample.Worker;

var builder = Host.CreateApplicationBuilder(args);

builder.Services.AddHeapCareLogging(builder.Configuration, builder.Environment);
builder.Services.AddObservability(builder.Configuration);
builder.Services.AddOpenTelemetry()
    .WithTracing(tracing => tracing.AddSource(Worker.ActivitySourceName));

builder.Services.AddHostedService<Worker>();

var host = builder.Build();
host.Run();
