# Testing

## Pyramid that works for services
- **Integration tests (most value)**: real HTTP pipeline (`WebApplicationFactory<Program>`) + real database
  engine. Catches auth, serialization, validation, EF translation, constraints, concurrency.
- **Unit tests**: domain logic, value objects, pure functions, tricky algorithms. No mocking of `DbContext`.
- **Architecture tests**: layering rules (NetArchTest.Rules / ArchUnitNET).
- **Load/smoke tests**: before releases on critical endpoints.

Frameworks: xUnit v3 (`xunit.v3`), MSTest 3/4, or TUnit are all fine; match the repo. Assertions: plain
`Assert`, Shouldly, or AwesomeAssertions (FluentAssertions v8+ is commercial).

## Creating the test project (.NET 10 SDK)
`dotnet new xunit3` is not installed by default. Copy `templates/Tests.csproj` instead, then:
```
dotnet sln add tests/Store.Api.Tests      # REQUIRED: a test project outside the solution is silently skipped
dotnet test                               # from the solution folder
```
- xUnit v3 runs on **Microsoft.Testing.Platform (MTP)**. On the .NET 10 SDK put
  `"test": { "runner": "Microsoft.Testing.Platform" }` in `global.json` and do NOT reference
  `Microsoft.NET.Test.Sdk` / `xunit.runner.visualstudio`; mixing them fails with
  "Testing with VSTest target is no longer supported by Microsoft.Testing.Platform on .NET 10 SDK".
- Repos still on VSTest (older SDKs, MSTest/NUnit with the VSTest adapter) keep `Microsoft.NET.Test.Sdk`; do not
  half-migrate a solution.
- Analyzer rules that fight test conventions (CA1707 underscores, CA1711 `*Collection`) are relaxed for
  `*Tests` projects in `templates/Directory.Build.props`.

## Never use EF InMemory or SQLite-in-memory to test Postgres/SQL Server behavior
They ignore constraints, transactions, case sensitivity, `ILike`, `ExecuteUpdate` semantics and concurrency.
Tests pass, production breaks.

## Real database in tests
Docker available -> Testcontainers:
```csharp
public sealed class ApiFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    private readonly PostgreSqlContainer _pg = new PostgreSqlBuilder().WithImage("postgres:17-alpine").Build();
    protected override void ConfigureWebHost(IWebHostBuilder b) =>
        b.UseSetting("ConnectionStrings:Default", _pg.GetConnectionString());
    public async ValueTask InitializeAsync() => await _pg.StartAsync();
    public override async ValueTask DisposeAsync() { await _pg.DisposeAsync(); await base.DisposeAsync(); }
}
```
No Docker -> use the local server with a **unique database per test run** and drop it at the end:
```csharp
var db = $"app_test_{Guid.NewGuid():N}";
var cs = new NpgsqlConnectionStringBuilder(baseCs) { Database = db }.ConnectionString;
// override config with cs; app migrates on start in tests; DROP DATABASE ... WITH (FORCE) in DisposeAsync
```
Read the base connection string from an env var (`TEST_DB_CONNECTION`) with a local default so CI can set it.
Reset data between tests with Respawn (`Respawner.CreateAsync(conn, new() { DbAdapter = DbAdapter.Postgres })`)
or by giving each test unique data (unique SKUs/emails) so tests can run in parallel.

## Program visibility
Minimal hosting: add `public partial class Program;` at the end of `Program.cs` (or
`<InternalsVisibleTo Include="X.Tests" />`) so `WebApplicationFactory<Program>` can see it.

## Auth in tests
Either call the real token endpoint, or register a test auth handler:
```csharp
services.AddAuthentication("Test").AddScheme<AuthenticationSchemeOptions, TestAuthHandler>("Test", _ => { });
```
Keep at least one test that goes through the real JWT validation path.

## What to test for every endpoint
Happy path (status + body shape), validation failure (400 + errors), unauthenticated (401), forbidden/other
user's resource (403/404), not found (404), conflict (409) where applicable.

## Concurrency test (mandatory for stock/balance/counter logic)
```csharp
[Fact]
public async Task Parallel_orders_never_oversell()
{
    var productId = await CreateProduct(stock: 10);
    var tasks = Enumerable.Range(0, 50).Select(_ => PlaceOrder(productId, qty: 1));
    var results = await Task.WhenAll(tasks);
    Assert.Equal(10, results.Count(r => r.StatusCode == HttpStatusCode.Created));
    Assert.All(results.Where(r => r.StatusCode != HttpStatusCode.Created), r => Assert.Equal(HttpStatusCode.Conflict, r.StatusCode));
    Assert.Equal(0, (await GetProduct(productId)).Stock);
}
```

## Time, randomness, ids
Inject `TimeProvider`; in tests use `FakeTimeProvider` (`Microsoft.Extensions.TimeProvider.Testing`).

## Running
`dotnet test` with `--logger trx` and coverage (`--collect:"XPlat Code Coverage"` or Microsoft.Testing.Platform
code coverage). Coverage is a smell detector, not a target; 100% of the money paths matters more than 80% overall.
