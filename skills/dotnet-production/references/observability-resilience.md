# Observability and resilience

## Logging
- `ILogger<T>` with message templates: `log.LogInformation("Order {OrderId} placed for {Total}", id, total)`.
  Never `$"..."` interpolation (breaks structure, allocates).
- Hot paths: source-generated logging
```csharp
static partial class Log
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "Insufficient stock for product {ProductId}")]
    public static partial void InsufficientStock(this ILogger logger, int productId);
}
```
- Levels: Information for business events, Warning for handled anomalies, Error for failures needing a look,
  Critical for outages. Debug/Trace off in production. Set `Microsoft.AspNetCore` to Warning.
- **Log volume costs throughput.** One Information line per request on a hot path (e.g. "Order 123 placed") is
  a measurable tax, and the console provider is the slowest sink (measured in this skill's benchmark). For
  per-request business events prefer a metric counter + the trace span; keep Information logs for rarer events,
  and use the JSON console or OTLP exporter (async, batched) in production.
- Sink: OpenTelemetry logs exporter (OTLP) or Serilog (`Serilog.AspNetCore`) with JSON console output for
  containers. One of them, not both writing the same events.
- Every log line carries trace id/span id automatically when using OpenTelemetry or `ActivityTrackingOptions`.

## OpenTelemetry (traces, metrics, logs)
```csharp
builder.Services.AddOpenTelemetry()
    .ConfigureResource(r => r.AddService(builder.Environment.ApplicationName))
    .WithTracing(t => t
        .AddAspNetCoreInstrumentation()
        .AddHttpClientInstrumentation()
        .AddNpgsql())                                  // Npgsql.OpenTelemetry (using Npgsql;)
    .WithMetrics(m => m
        .AddAspNetCoreInstrumentation()
        .AddHttpClientInstrumentation()
        .AddRuntimeInstrumentation()
        .AddMeter("Store.Orders"))                     // your custom Meter
    .WithLogging(configureOptions: o => { o.IncludeScopes = true; o.IncludeFormattedMessage = true; })
    .UseOtlpExporter();                                // one exporter for traces, metrics AND logs
// Per-signal alternative: .AddOtlpExporter() inside each With*() (logs need their own, or they are not exported).
// Prometheus pull instead: OpenTelemetry.Exporter.Prometheus.AspNetCore + app.MapPrometheusScrapingEndpoint().
```
- Endpoint via `OTEL_EXPORTER_OTLP_ENDPOINT` env var. In dev, the .NET Aspire dashboard is a zero-config viewer.
- Custom metrics: `Meter` + `Counter<long>` / `Histogram<double>` via `IMeterFactory`. Count business events
  (orders placed, payments failed), not just HTTP.
- Do not put high-cardinality values (user id, order id) in metric tags; put them in traces/logs.
- .NET Aspire `ServiceDefaults` project bundles OTel + health + resilience + service discovery: use it when
  building multi-service solutions with Aspire.

## Health checks
```csharp
builder.Services.AddHealthChecks()
    .AddDbContextCheck<AppDbContext>(tags: ["ready"]);   // Microsoft.Extensions.Diagnostics.HealthChecks.EntityFrameworkCore
app.MapHealthChecks("/health/live", new() { Predicate = _ => false }).AllowAnonymous();  // process up
app.MapHealthChecks("/health/ready", new() { Predicate = c => c.Tags.Contains("ready") }).AllowAnonymous();
app.MapHealthChecks("/health").AllowAnonymous();          // everything; for simple setups
```
- Liveness never checks dependencies (a DB outage must not restart every pod). Readiness does.
- Health responses do not leak connection strings or exception details publicly.

## Outbound HTTP resilience
```csharp
builder.Services.AddHttpClient<PaymentsClient>(c => c.BaseAddress = new(cfg["Payments:BaseUrl"]!))
    .AddStandardResilienceHandler();   // Microsoft.Extensions.Http.Resilience (Polly v8): retry w/ jitter,
                                       // circuit breaker, attempt + total timeouts
```
- Retries only for idempotent operations or with idempotency keys.
- Timeouts everywhere: total request timeout < upstream caller's timeout.
- Hedging (`AddStandardHedgingHandler`) for latency-critical idempotent reads across replicas.
- Non-HTTP: `Microsoft.Extensions.Resilience` / Polly `ResiliencePipeline` for brokers, SDKs.

## Graceful shutdown
- Honor `CancellationToken` in hosted services; `HostOptions.ShutdownTimeout` (default 30s) for draining.
- Kubernetes: readiness fails first, `preStop` sleep 5-10s so the load balancer stops routing, then SIGTERM.
- Background work in flight should be resumable (outbox, durable queue), not lost on shutdown.

## Alerts worth having (SLO-based)
Error rate (5xx) > threshold, p95 latency > SLO, saturation (CPU, thread pool queue length, DB pool waits),
health readiness failing, dead-letter queue depth, outbox lag.
