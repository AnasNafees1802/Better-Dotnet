# HTTP APIs with ASP.NET Core

## Minimal APIs or controllers
- New services: minimal APIs with `MapGroup` per feature, `TypedResults`, endpoint filters. Faster startup,
  AOT-friendly, less ceremony. Controllers remain fine in existing codebases; do not mix styles per feature.
- One file per feature slice is a good default:

```csharp
public static class ProductEndpoints
{
    public static RouteGroupBuilder MapProducts(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/products").WithTags("Products");
        g.MapGet("/", List).AllowAnonymous();
        g.MapGet("/{id:int}", Get).AllowAnonymous().WithName("GetProduct");
        g.MapPost("/", Create).RequireAuthorization();
        return g;
    }

    static async Task<Results<Ok<ProductDto>, NotFound>> Get(int id, AppDbContext db, CancellationToken ct)
        => await db.Products.AsNoTracking().Where(p => p.Id == id)
               .Select(p => new ProductDto(p.Id, p.Name, p.Sku, p.Price, p.Stock))
               .FirstOrDefaultAsync(ct) is { } dto ? TypedResults.Ok(dto) : TypedResults.NotFound();

    static async Task<Results<Created<ProductDto>, Conflict<ProblemDetails>>> Create(
        CreateProductRequest req, AppDbContext db, CancellationToken ct) { /* ... */ }
}
```
- `Results<T1,T2,...>` makes OpenAPI accurate and the compiler checks the possible responses.
- Route constraints (`{id:int}`, `{id:guid}`) reject garbage before your code runs.

## Validation
- .NET 10: `builder.Services.AddValidation();` validates DataAnnotations on minimal API parameters
  automatically (source generated) and returns 400 ProblemDetails. Annotate request records:
  `public sealed record CreateProductRequest([Required, MaxLength(200)] string Name, [Range(0, 1_000_000)] decimal Price);`
  Validation of records requires the attributes on constructor parameters; apply `[property: ...]` only if
  you also need them for other frameworks. Classes need public properties with attributes.
- Complex/cross-field rules: FluentValidation (Apache-2.0, still free) via an endpoint filter, or
  `IValidatableObject`.
- Validate collections: max item count, each item valid, no duplicates where meaningful.
- Business-rule failures (insufficient stock, invalid state transition) are 409 or 422, not 400 and not 500.

## Errors: ProblemDetails everywhere

```csharp
builder.Services.AddProblemDetails(o => o.CustomizeProblemDetails = c =>
{
    c.ProblemDetails.Extensions["traceId"] = Activity.Current?.Id ?? c.HttpContext.TraceIdentifier;
});
builder.Services.AddExceptionHandler<GlobalExceptionHandler>();
...
app.UseExceptionHandler();
app.UseStatusCodePages();

sealed class GlobalExceptionHandler(ILogger<GlobalExceptionHandler> log, IProblemDetailsService pds) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext ctx, Exception ex, CancellationToken ct)
    {
        if (ex is OperationCanceledException && ctx.RequestAborted.IsCancellationRequested)
        {   // client left: nothing to send; record 499 instead of a misleading 200/500
            if (!ctx.Response.HasStarted) ctx.Response.StatusCode = 499;
            return true;
        }
        log.LogError(ex, "Unhandled exception for {Method} {Path}", ctx.Request.Method, ctx.Request.Path);
        ctx.Response.StatusCode = ex switch { BadHttpRequestException => 400, _ => 500 };
        return await pds.TryWriteAsync(new() { HttpContext = ctx, Exception = ex,
            ProblemDetails = { Title = "An unexpected error occurred." } });   // no ex.Message to clients
    }
}
```
- Expected failures (not found, conflict, validation) are return values (`TypedResults.NotFound()` or a
  `Result<T>`), not exceptions. Exceptions are for the unexpected. Throwing for control flow costs ~microseconds
  each and pollutes error telemetry.

## Pagination contract
```csharp
public sealed record PagedResponse<T>(IReadOnlyList<T> Items, int Page, int PageSize, int TotalCount);
// clamp, never trust: page = Math.Max(1, page); pageSize = Math.Clamp(pageSize, 1, 100);
```
Reject or clamp; document which. For infinite scroll / large sets use cursor (keyset) pagination.

## Status codes cheat sheet
| Case | Code |
|---|---|
| Created | 201 + `Location` (`TypedResults.CreatedAtRoute` / `Created($"/api/x/{id}", dto)`) |
| Updated, returning body | 200; no body 204 |
| Deleted | 204 (idempotent: deleting missing resource -> 404 or 204, pick one, be consistent) |
| Validation | 400 ProblemDetails with `errors` |
| No/invalid credentials | 401 (framework) |
| Authenticated but not allowed | 403 (or 404 to hide existence) |
| Conflict: duplicate, concurrency, insufficient stock | 409 |
| Rate limited | 429 + `Retry-After` |
| Dependency down | 503 |

## Idempotency
Payments, orders, any POST clients retry: accept `Idempotency-Key` header, store key + request hash +
response for 24h (unique index on key), replay stored response on repeat, 409/422 if same key different body.

## Versioning
`Asp.Versioning.Http`: URL segment (`/api/v1/...`) for public APIs is most cache- and tooling-friendly.
Never break a published contract: add fields, do not rename/remove; deprecate with a sunset date.

## OpenAPI
```csharp
builder.Services.AddOpenApi();            // Microsoft.AspNetCore.OpenApi, .NET 9+
app.MapOpenApi();                         // /openapi/v1.json; restrict or disable in Production if not public
```
UI: Scalar (`Scalar.AspNetCore`) or Swagger UI pointing at the generated document, Development only unless
the API is public. Add a bearer security scheme via a document transformer when using JWT.

## JSON
- System.Text.Json defaults in ASP.NET Core: camelCase, case-insensitive read. Keep them.
- Enums as strings: `JsonStringEnumConverter` (configure via `ConfigureHttpJsonOptions`).
- Never accept `object`/`dynamic`/`JsonElement` blobs where a typed DTO works.
- `decimal` survives JSON; `double` does not for money.

## Request limits and timeouts
```csharp
builder.WebHost.ConfigureKestrel(k => { k.Limits.MaxRequestBodySize = 1_048_576; k.AddServerHeader = false; });
builder.Services.AddRequestTimeouts(o => o.DefaultPolicy = new() { Timeout = TimeSpan.FromSeconds(30) });
app.UseRequestTimeouts();
```

## Rate limiting
```csharp
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.AddPolicy("auth", ctx => RateLimitPartition.GetFixedWindowLimiter(
        ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(1) }));
});
app.UseRateLimiter();                     // after UseRouting / auth if partitioning by user
authGroup.RequireRateLimiting("auth");
```
In-process limiters are per instance; for a global limit use the gateway (YARP, API Management, nginx) or Redis.

## Caching reads
- `OutputCache` for anonymous GETs (tag-based eviction on writes: `IOutputCacheStore.EvictByTagAsync`).
- `HybridCache` (`Microsoft.Extensions.Caching.Hybrid`) for data caching: L1 memory + optional L2 (Redis),
  stampede protection built in. Prefer it over hand-rolled `IMemoryCache` + `IDistributedCache` code.
- `ETag`/`If-None-Match` for large resources clients poll.
