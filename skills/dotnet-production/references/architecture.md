# Architecture: choose the smallest structure that holds

## Decision table

| Signals | Structure |
|---|---|
| < ~15 endpoints, CRUD, one team, short-lived or internal | Single project, feature folders / vertical slices |
| Real domain rules, several areas, multi-year life, 2+ devs | Vertical slices in one API + `Domain` project, or Clean Architecture |
| Several bounded contexts, one deployable, team per area | Modular monolith (one host, modules with own schema + public contracts) |
| Independent scaling/deploy cadence proven, platform team exists | Services (start by extracting a module of the modular monolith) |

Upgrade path is cheap from slices -> modules -> services if module boundaries are respected. The reverse
(microservices merged back) is expensive. Default to the left-most row that fits.

## Vertical slice layout
```
src/Store.Api/
  Program.cs
  Features/
    Products/ ProductEndpoints.cs  ProductDtos.cs
    Orders/   PlaceOrder.cs  GetOrder.cs  OrderEndpoints.cs
  Domain/     Product.cs  Order.cs           # entities with behavior
  Infrastructure/ AppDbContext.cs  Configurations/  Migrations/
  Common/     Pagination.cs  ProblemDetails/  Auth/
tests/Store.Api.Tests/ (integration)  tests/Store.Domain.Tests/ (unit, optional)
```
Each slice owns request, validation, handler, response. Shared code is promoted to `Common` only after the
second real use.

## Clean Architecture layout (when the domain warrants it)
```
src/Store.Domain          # entities, value objects, domain events, no package references (or almost none)
src/Store.Application     # use cases (handlers), ports (interfaces) the use cases need, DTOs, validation
src/Store.Infrastructure  # EF Core, external services, implementations of ports
src/Store.Api             # host, endpoints, DI composition root, auth, middleware
```
- Dependency rule: Api -> Application -> Domain; Infrastructure -> Application. Enforce with an
  architecture test (NetArchTest.Rules or ArchUnitNET) so it does not erode.
- Pragmatic variant (common, fine): Application references EF Core and uses `DbContext` through an
  `IAppDbContext` interface exposing `DbSet<T>`s. Avoids repository boilerplate while keeping hosts thin.
- Do not create interfaces for classes with one implementation unless it is a port to infrastructure (time,
  email, payment, storage) or you need the seam for tests.

## Handlers without MediatR
MediatR is commercial since v13. A use case is just a class:
```csharp
public sealed class PlaceOrderHandler(AppDbContext db, TimeProvider clock, ILogger<PlaceOrderHandler> log)
{
    public async Task<Result<OrderDto>> Handle(PlaceOrderCommand cmd, CancellationToken ct) { ... }
}
// register: builder.Services.AddScoped<PlaceOrderHandler>();  inject into the endpoint.
```
Cross-cutting concerns (logging, validation, transactions) go in endpoint filters, middleware, or decorators
(Scrutor `Decorate`) instead of a pipeline library. If the codebase already uses MediatR, keep it and flag
the license for the user.

## Result pattern for expected failures
```csharp
public readonly record struct Error(string Code, string Message, ErrorKind Kind);
public enum ErrorKind { Validation, NotFound, Conflict, Forbidden }
public sealed class Result<T> { /* IsSuccess, Value, Error; implicit conversions from T and Error */ }
// Map at the edge: ErrorKind.NotFound -> 404, Conflict -> 409, Validation -> 400 ProblemDetails.
```
Keep it tiny and in-house, or use an existing library already in the repo. Do not mix "throw for not found"
and "Result for not found" in one codebase.

## Domain modeling (DDD-lite)
- Entities protect invariants: private setters, methods (`order.AddLine(product, qty)`), factory methods.
- Aggregates are consistency boundaries: one transaction modifies one aggregate; cross-aggregate effects via
  domain events handled in the same transaction (in-process) or integration events via outbox (cross-service).
- Value objects as `record` / `readonly record struct` (Money, Email, Sku) with validation in the constructor.
- Strongly typed ids (`readonly record struct OrderId(int Value)`) prevent mixing ids; worth it in large
  domains, noise in small ones. With EF, add a value converter.

## Modular monolith rules
- Each module: own `DbContext` and schema (`HasDefaultSchema("orders")`), internal types by default, a small
  public contracts assembly (`Orders.Contracts`) for other modules.
- Modules talk via contracts (in-process interface calls or in-process events), never via each other's tables.
- One composition root (`Program.cs`) calls `builder.AddOrdersModule()`, `app.MapOrdersModule()`.

## Configuration
```csharp
builder.Services.AddOptions<JwtOptions>()
    .Bind(builder.Configuration.GetSection(JwtOptions.Section))
    .ValidateDataAnnotations()
    .ValidateOnStart();                       // fail at boot, not at first request
```
Never read `IConfiguration["..."]` deep inside business code. Options classes are `sealed` with `required`
members. Use `IOptionsMonitor<T>` only when values change at runtime.

## Cross-cutting checklist for an enterprise service
Auth, authorization policies, tenant isolation (if multi-tenant), validation, ProblemDetails, correlation
(trace ids via OpenTelemetry), structured logs, metrics, health (live + ready), rate limiting, timeouts,
resilience for outbound calls, idempotency for retried writes, audit trail for sensitive changes, outbox for
reliable events, migrations strategy, feature flags (`Microsoft.FeatureManagement`) for risky rollouts.
Add each when a real requirement needs it; list the ones you skipped in the final report.
