# EF Core (8/9/10) for production

## Registration

```csharp
// PostgreSQL (Npgsql.EntityFrameworkCore.PostgreSQL). Build the data source once (pooling, type mapping).
builder.Services.AddDbContextPool<AppDbContext>(o => o
    .UseNpgsql(builder.Configuration.GetConnectionString("Default"), npg => npg
        .EnableRetryOnFailure(maxRetryCount: 5)      // transient faults; see "Execution strategy"
        .MigrationsHistoryTable("__ef_migrations_history"))
    .UseSnakeCaseNamingConvention()                  // EFCore.NamingConventions: idiomatic Postgres names
    .ConfigureWarnings(w => w.Throw(RelationalEventId.MultipleCollectionIncludeWarning)));

// SQL Server: .UseSqlServer(cs, sql => sql.EnableRetryOnFailure())
```

- `AddDbContextPool` reuses context instances: do not keep per-request state in fields of the context.
- In Development only: `EnableSensitiveDataLogging()` and `EnableDetailedErrors()`. Never in Production.
- One `DbContext` per unit of work (request). Never singleton. Never shared across threads.
- `DbContext` already is a Unit of Work + repository. Do not wrap it in a generic `IRepository<T>`; that hides
  `AsNoTracking`, projection and `Include`, and leaks `IQueryable` anyway. A specific repository per aggregate
  is acceptable in Clean Architecture when the domain layer must not reference EF.

## Modeling

```csharp
public sealed class Product
{
    public int Id { get; private set; }
    public required string Name { get; set; }
    public required string Sku { get; set; }
    public decimal Price { get; set; }
    public int Stock { get; set; }
    public uint Version { get; private set; }          // Postgres xmin concurrency token
}

sealed class ProductConfig : IEntityTypeConfiguration<Product>
{
    public void Configure(EntityTypeBuilder<Product> b)
    {
        b.Property(p => p.Name).HasMaxLength(200);
        b.Property(p => p.Sku).HasMaxLength(64);
        b.HasIndex(p => p.Sku).IsUnique();
        b.Property(p => p.Price).HasPrecision(18, 2);
        b.ToTable(t =>
        {
            t.HasCheckConstraint("ck_products_stock_nonneg", "stock >= 0");
            t.HasCheckConstraint("ck_products_price_nonneg", "price >= 0");
        });
        b.Property(p => p.Version).IsRowVersion();     // Npgsql maps uint + IsRowVersion to xmin
        // SQL Server: public byte[] RowVersion { get; set; } + .IsRowVersion()
    }
}
// in OnModelCreating: modelBuilder.ApplyConfigurationsFromAssembly(typeof(AppDbContext).Assembly);
```

Rules:
- Every string has a max length. Money is `decimal` with explicit precision. Never `float`/`double` for money.
- Uniqueness and invariants live in the database (unique index, check constraint, FK). C# validation is UX;
  the DB constraint is the guarantee under concurrency.
- Index every foreign key you filter or join on (EF creates FK indexes by convention; verify composite ones).
- Timestamps: `DateTimeOffset` (or `DateTime` with Kind=Utc). Npgsql maps to `timestamptz` and rejects
  non-UTC `DateTime` values for `timestamptz` since Npgsql 6. Store UTC, convert at the edge.
- Enums: `HasConversion<string>()` for readability, or Postgres enums via `MapEnum` when the set is stable.
- Value objects: complex types (`ComplexProperty`, EF 8+) or owned types. JSON columns (`ToJson()`) for
  document-shaped data that you do not query relationally.
- Soft delete: global query filter `HasQueryFilter(e => !e.IsDeleted)` plus a partial unique index
  (`.HasFilter("is_deleted = false")`). EF 10 supports named filters so you can disable one at a time.
- Audit columns (CreatedAt/UpdatedAt/CreatedBy) via a `SaveChangesInterceptor`, not repeated in handlers.

## Querying

```csharp
// Read path: no tracking, projection, server-side paging, stable order.
var page = await db.Products
    .AsNoTracking()
    .Where(p => search == null || EF.Functions.ILike(p.Name, $"%{search}%"))   // parameterized
    .OrderBy(p => p.Id)
    .Skip((pageNumber - 1) * pageSize).Take(pageSize)
    .Select(p => new ProductDto(p.Id, p.Name, p.Sku, p.Price, p.Stock))
    .ToListAsync(ct);
```

- Always `OrderBy` before `Skip/Take` (otherwise paging is nondeterministic).
- Large tables: keyset pagination (`Where(p => p.Id > lastId).Take(n)`) beats `OFFSET` deep in the set.
- `CountAsync` on huge tables is expensive; consider returning `hasNext` (take n+1) instead of total count.
- Escape LIKE wildcards in user search input if exact semantics matter (`%`, `_`, `\`). For real search use
  Postgres full-text (`tsvector` + GIN index) or trigram (`pg_trgm` + GIN) indexes.
- Collections: `AsSplitQuery()` when including multiple collections (avoids cartesian explosion).
- N+1: never query inside a `foreach` over results. Turn on `LogTo`/logging in dev and look at the SQL.
- Hot, fixed-shape queries: `EF.CompileAsyncQuery`.
- Streaming large results: `AsAsyncEnumerable()` and process incrementally; never `ToList()` 1M rows.
- EF Core throws for untranslatable expressions in `Where`/`OrderBy`, but silently runs C# in the final
  `Select` (top-level client evaluation). Calling your own methods there can pull whole rows; read the
  generated SQL (`ToQueryString()`) for anything non-trivial.

## Writing

```csharp
// Bulk, set-based (EF 7+): no load, one round trip.
await db.Products.Where(p => p.Stock == 0).ExecuteDeleteAsync(ct);
await db.Orders.Where(o => o.Id == id).ExecuteUpdateAsync(s => s.SetProperty(o => o.Status, OrderStatus.Paid), ct);
```

### Concurrency: stock, balances, counters (the oversell problem)

Read-then-write without protection loses updates under parallel requests. Pick one:

1. **Atomic conditional update** (best for counters/stock, no retries needed):
```csharp
var affected = await db.Products
    .Where(p => p.Id == line.ProductId && p.Stock >= line.Quantity)
    .ExecuteUpdateAsync(s => s.SetProperty(p => p.Stock, p => p.Stock - line.Quantity), ct);
if (affected == 0) return Conflict("Insufficient stock");   // or not found; check separately
```
   Run all lines plus the order insert in one transaction so a later failing line rolls back earlier ones.
   Sort lines by ProductId before updating to keep lock order consistent (prevents deadlocks).

2. **Optimistic concurrency** (token `xmin`/rowversion): catch `DbUpdateConcurrencyException`, reload, retry
   a bounded number of times or return 409 to the client. Good for edits of whole aggregates.

3. **Pessimistic lock**: `SELECT ... FOR UPDATE` via `FromSql($"SELECT * FROM products WHERE id = {id} FOR UPDATE")`
   inside a transaction. Use when the decision needs several reads. Keep transactions short.

Plus the DB check constraint (`stock >= 0`) as the last line of defense.

### Transactions and the execution strategy

`EnableRetryOnFailure` + a user transaction throws unless wrapped:
```csharp
var strategy = db.Database.CreateExecutionStrategy();
return await strategy.ExecuteAsync(async () =>
{
    await using var tx = await db.Database.BeginTransactionAsync(ct);
    // ... ExecuteUpdateAsync / Add / SaveChangesAsync ...
    await tx.CommitAsync(ct);
    return result;
});
```
The delegate may run more than once, so it must be replayable:
- Prefer set-based statements (`ExecuteUpdateAsync`, inserts with natural keys) that are safe to repeat.
- Do not mutate state outside the delegate. Safest is a **fresh context per attempt**
  (`await using var db = await dbFactory.CreateDbContextAsync(ct);` from `IDbContextFactory<T>` inside the lambda).
  Reusing the request context works only if you `db.ChangeTracker.Clear()` first and re-add everything.
- A transient failure **during commit** leaves the outcome unknown. For non-idempotent writes use
  `strategy.ExecuteInTransactionAsync(operation, verifySucceeded: ...)` (checks e.g. that the order row exists)
  or make the operation idempotent (idempotency key with a unique index).

### Unique violations -> 409

```csharp
catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
{
    return TypedResults.Conflict(...);
}
// SQL Server: SqlException { Number: 2627 or 2601 }
```
Do not pre-check with `AnyAsync` and then insert: that is a race. The constraint is the check; pre-checking is
only for nicer error messages.

## Migrations

- Create: `dotnet ef migrations add <Name> -p src/Infrastructure -s src/Api -o Persistence/Migrations`.
- Review every generated migration (data loss: column drops, renames detected as drop+add).
- Development: `await db.Database.MigrateAsync()` at startup is fine.
- Production: generate an idempotent script (`dotnet ef migrations script --idempotent`) or a bundle
  (`dotnet ef migrations bundle --self-contained -r linux-x64`) and run it as a pipeline step or init job,
  once, before the new version starts. Auto-migrate on startup with N replicas races and couples deploys.
  EF 9+ takes a migration lock, but a failed migration still crashes every replica at boot.
- Zero-downtime: expand/contract. Add nullable column -> deploy code writing both -> backfill -> make required
  -> remove old. Never rename a column in one step under live traffic.
- Keep `dotnet-ef` pinned as a local tool (`dotnet new tool-manifest`, `dotnet tool install dotnet-ef`).
- Model snapshot conflicts in teams: rebase, delete your migration, re-add.

## Diagnosing

- `optionsBuilder.LogTo(Console.WriteLine, LogLevel.Information)` in dev, or `Microsoft.EntityFrameworkCore.Database.Command` at Information.
- OpenTelemetry: `Npgsql.OpenTelemetry` (`.AddNpgsql()` on tracing) or `OpenTelemetry.Instrumentation.EntityFrameworkCore`.
- Postgres: `pg_stat_statements` for slow queries; `EXPLAIN (ANALYZE, BUFFERS)` on the SQL from `ToQueryString()`.

## Common EF bugs to catch in review

| Bug | Fix |
|---|---|
| `ToList()` then `.Where()` (filtering in memory) | Keep it `IQueryable` until the end |
| `FirstOrDefault()` without `OrderBy` for "latest" | Add `OrderByDescending` |
| Returning entities from controllers (cycles, overposting, lazy load) | DTO projection |
| `Update(entity)` on a detached graph (marks everything modified) | Load + set properties, or `ExecuteUpdate` |
| `Count() > 0` | `AnyAsync` |
| `Include` chains for read models | `Select` projection |
| `DbContext` in a singleton / background service field | `IServiceScopeFactory` / `IDbContextFactory<T>` |
| `async` lambda in `ForEach` | `foreach` + `await` |
| Sync `SaveChanges()` / `ToList()` in async code | Async versions with `ct` |
| String-built SQL | `FromSql($"...")`, `SqlQuery<T>($"...")` |
