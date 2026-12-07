# Background work and messaging

## Hosted services
```csharp
public sealed class OutboxPublisher(IServiceScopeFactory scopes, TimeProvider clock, ILogger<OutboxPublisher> log)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2), clock);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();              // fresh DbContext per iteration
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                await PublishBatch(db, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { log.LogError(ex, "Outbox iteration failed"); }  // never let the loop die silently
        }
    }
}
```
- Since .NET 8, an unhandled exception in `ExecuteAsync` stops the host by default
  (`BackgroundServiceExceptionBehavior.StopHost`). Catch per iteration.
- Do not block `StartAsync`; long work belongs in `ExecuteAsync`.
- Multiple instances run the same hosted service: coordinate with DB row locking
  (`FOR UPDATE SKIP LOCKED`), a distributed lock, or leader election.

## In-process queues
`Channel<T>` (bounded) + a `BackgroundService` consumer for fire-and-forget work inside one instance.
It is lost on crash/restart: only for work you can afford to lose or rebuild.
Never `_ = Task.Run(...)` from a request with a scoped service; the scope is disposed under it.

## Scheduled and durable jobs
- Hangfire (Postgres/SQL storage, dashboard) or Quartz.NET (clustered) or TickerQ for cron and retries.
- Cloud: Azure Functions / AWS Lambda + EventBridge scheduler / Kubernetes CronJob for isolated jobs.

## Transactional outbox (reliable events)
Problem: save to DB and publish to broker are two systems; one can fail.
1. In the same transaction as the business change, insert an `outbox_messages` row (type, payload JSON,
   occurred_at, processed_at null).
2. A publisher reads unprocessed rows with `FOR UPDATE SKIP LOCKED`, publishes, marks processed.
3. Consumers are idempotent (inbox table or natural idempotency) because delivery is at-least-once.
Libraries that implement this: Wolverine (MIT), CAP (MIT), MassTransit (commercial v9+), NServiceBus
(commercial). Hand-rolled is ~100 lines and fine for one broker.

## Brokers
- RabbitMQ (`RabbitMQ.Client` 7.x async API), Azure Service Bus (`Azure.Messaging.ServiceBus`), Kafka
  (`Confluent.Kafka`), AWS SQS/SNS. Use the official SDK directly or a thin abstraction you own.
- Every consumer: idempotent, bounded retries with backoff, dead-letter queue, poison-message alerting,
  correlation/trace context propagated in headers (OpenTelemetry propagators).
- Message contracts are versioned public APIs: additive changes only.
