# HeapCare Observability

Shared .NET observability primitives used by HeapCare hospital-system services.

## Packages

| Package | Purpose |
|---|---|
| `HeapCare.Observability` | Structured logging, OTLP tracing and metrics, Prometheus scraping export, and dependency health-check registration |
| `HeapCare.Observability.AspNetCore` | ASP.NET Core host-builder integration for the shared Serilog configuration |
| `HeapCare.Observability.Worker` | W3C trace-context injection/extraction helpers for background workers and message consumers |

All three packages target .NET 9. They are consumed by the .NET 10 HeapCare API and are built and tested in this repository's CI before publication to GitHub Packages.

## Install

Add the GitHub Packages NuGet feed for the HeapCare organization and authenticate with an identity that has `read:packages` access:

```bash
dotnet add package HeapCare.Observability
dotnet add package HeapCare.Observability.AspNetCore
# Optional: add this only to services that host background workers/message consumers.
dotnet add package HeapCare.Observability.Worker
```

Do not place a package token in project files, build arguments, source control or application logs. Use the package-consumer's secret-management mechanism.

## ASP.NET Core setup

The API uses the ASP.NET Core host integration, OpenTelemetry registration and health-check registration:

```csharp
using HeapCare.Observability.AspNetCore.Extensions;
using HeapCare.Observability.Extensions;

var builder = WebApplication.CreateBuilder(args);

builder.Host.UseHeapCareObservability();
builder.Services.AddObservability(builder.Configuration);
builder.Services.AddObservabilityHealthChecks();

var app = builder.Build();

app.MapPrometheusScrapingEndpoint();
app.Run();
```

A service can register its own additional instrumentations alongside the shared registration. Keep service-specific instrumentation at the application boundary rather than duplicating the common exporters and resource configuration.

## Configuration

`AddObservability` reads:

```json
{
  "ApplicationName": "HeapCare.Api",
  "OpenTelemetry": {
    "ServiceName": "HeapCare.Api",
    "OtlpEndpoint": "http://otel-collector:4317"
  },
  "ElasticConfiguration": {
    "Uri": "http://elasticsearch:9200"
  }
}
```

- `OpenTelemetry:ServiceName` sets the telemetry service resource name. It defaults to `DefaultService` when omitted.
- `OpenTelemetry:OtlpEndpoint` is the OTLP gRPC endpoint. It defaults to `http://localhost:4317`.
- `ApplicationName` is used as the Serilog Application property; otherwise the host environment's application name is used.
- `ElasticConfiguration:Uri` enables the optional Elasticsearch sink. When absent, logging is written to console.

The service should supply environment-specific endpoint values through deployment configuration. The sample values above are for local/container networking only; they are not production addresses.

## Background worker and message trace propagation

The optional `HeapCare.Observability.Worker` package provides W3C trace-context helpers for worker and message-handler boundaries without adding a queue, broker, scheduler or business workflow dependency.

- Inject the current W3C `traceparent` and optional `tracestate` into an outbound header carrier before enqueue/send.
- Extract those headers and start a `Consumer` activity using the remote parent context when a valid `traceparent` is present.
- Header names are matched case-insensitively. Duplicate or malformed context is rejected; no trace context is fabricated during injection.
- The helper deliberately does not propagate baggage. Do not put patient identifiers, MRNs, clinical text, credentials or authorization data in trace headers or baggage.
- A trace context is diagnostic correlation only. It is never an identity, tenant, permission or authorization source.

Example:

```csharp
using System.Diagnostics;
using HeapCare.Observability.Worker;

static readonly ActivitySource ActivitySource = new("HeapCare.Billing.Worker");

// Producer boundary: inject the active operation's W3C context into message headers.
var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
W3CTraceContextPropagator.Inject(Activity.Current, headers);

// Consumer boundary: use the received headers to parent the consumer span.
using var activity = W3CTraceContextPropagator.StartConsumerActivity(
    ActivitySource,
    "billing.invoice.process",
    headers);

// Run the handler while the consumer activity is current.
```

### Run the worker sample

The solution includes a runnable `BackgroundService` sample that registers its own `ActivitySource`, creates a producer activity, injects W3C headers into a bounded in-memory channel, and starts a consumer activity from those headers:

```bash
dotnet run --project samples/Sample.Worker
```

The sample emits synthetic sequence numbers only and exports telemetry to the configured OTLP gRPC endpoint (default: `http://localhost:4317`). Override `OpenTelemetry:OtlpEndpoint` for a different local collector.

**Important boundary:** the sample channel is in-memory and process-local. It demonstrates instrumentation and parent/child trace continuity only; it does not provide durability, delivery guarantees, retries, redelivery, dead-letter handling or broker integration. Each real broker/scheduler integration must add and test those behaviours against its provider. Never place patient identifiers or clinical content in trace headers, span attributes, baggage or logs.

## Health checks

`AddObservabilityHealthChecks` always registers a basic `self` liveness check and lets the host register additional dependency checks through `HealthCheckDependenciesCollection`. Map readiness/liveness routes in the host using the host's health-check endpoint policy. Do not expose detailed dependency errors or internal topology on a public endpoint.

## Metrics, traces and logs

- OTLP gRPC exports traces and metrics to the configured collector.
- ASP.NET Core and HttpClient instrumentation record request activity.
- SQL Client instrumentation records database spans; the API adds its provider-specific Npgsql instrumentation at the API boundary.
- Runtime and Process instrumentation contribute runtime/process metrics.
- Prometheus scraping export is enabled for the API's metrics endpoint.
- Serilog enriches console/optional Elasticsearch events with service, environment, machine and log-context fields.
- When a W3C `Activity.Current` exists, Serilog events also carry `TraceId`, `SpanId`, `ParentSpanId` (when present) and `TraceFlags`. These identifiers are read at event time, so nested HTTP/database spans can be joined to log records without creating a new trace.
- Events emitted outside an active W3C activity do not receive fabricated trace identifiers. A correlation ID remains a separate request/log-context field; it is not substituted for the W3C trace ID.

Use low-cardinality metric dimensions. Do not log patient names, MRNs, clinical notes, contact information, access/refresh tokens, credentials, OTP values or other patient-identifiable data. Keep trace baggage and exception payloads free of protected information. Trace/span identifiers are diagnostic metadata only and must never be used as authorization or patient identifiers.

## Upstream prerelease dependencies

The current metrics implementation uses `OpenTelemetry.Exporter.Prometheus.AspNetCore` and `OpenTelemetry.Instrumentation.Process`, which are prerelease upstream components. They remain explicitly pinned because the shared API currently depends on their exporter/instrumentation behavior. CI emits NuGet `NU5104` warnings for stable packages that include prerelease dependencies. These warnings are known and must not be hidden or represented as a fully stable upstream dependency set.

### Compatibility audit — 13 December 2026

The current project targets `net9.0` and pins OpenTelemetry core/exporter/hosting to `1.15.3`. The latest upstream package pages were checked before considering a dependency change:

- [`OpenTelemetry.Exporter.Prometheus.AspNetCore 1.21.0-beta.1`](https://www.nuget.org/packages/OpenTelemetry.Exporter.Prometheus.AspNetCore/1.21.0-beta.1) remains prerelease, targets `net10.0`, and declares an `OpenTelemetry >= 1.21.0` dependency. It is not a drop-in update for this `net9.0` package and its existing 1.15.x dependency family.
- [`OpenTelemetry.Instrumentation.Process 1.21.0-rc.1`](https://www.nuget.org/packages/OpenTelemetry.Instrumentation.Process/1.21.0-rc.1) remains a release candidate and declares `OpenTelemetry.Api >= 1.21.0`. Although it includes a .NET Standard 2.0 asset, it still requires a coordinated OpenTelemetry API/core upgrade.

**Upgrade gate:** do not update these two references in isolation. First plan and test a coordinated OpenTelemetry version-family upgrade (or replace the affected instrumentation/exporter), verify target frameworks and exporter behavior, then run the package tests plus HeapCare API and Local integrated observability acceptance. Until that is complete, keep the pinned dependencies and the visible `NU5104` advisories.

The remaining OpenTelemetry core/exporter/hosting/ASP.NET Core/HTTP/runtime/SQL Client references are pinned to stable versions in the 1.15.x family. Review the upstream package release notes and target-framework compatibility before changing this family.

## Build and verification

From the repository root:

```bash
dotnet restore
dotnet build --configuration Release --no-restore
dotnet test --configuration Release --no-build
dotnet format --verify-no-changes
dotnet pack --configuration Release
```

CI also publishes packages from `main` to GitHub Packages after build, test and format checks pass. A successful package build does not by itself prove every consuming application has restored and exercised the published package; the HeapCare.Local nine-service workflow performs the integrated API/observability verification.
