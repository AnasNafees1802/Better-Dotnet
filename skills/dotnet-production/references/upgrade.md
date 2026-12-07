# Upgrading .NET versions safely

## Process
1. Inventory: `dotnet --list-sdks`, every `<TargetFramework>`, `global.json`, Docker base images, CI images.
2. Baseline: build + tests green on the current version. Record warnings count and a quick perf baseline.
3. Add/update `global.json` to the new SDK. Centralize the TFM in `Directory.Build.props`.
4. Bump TFM (`net8.0` -> `net10.0`), then `Microsoft.*`, `System.*`, EF Core, Npgsql, ASP.NET packages to
   the matching major. Third-party packages to versions supporting the new TFM.
5. Build, fix errors, then fix new warnings (obsoletions carry SYSLIB/ASPDEPR ids with guidance).
6. Read breaking changes for every major skipped: https://learn.microsoft.com/dotnet/core/compatibility/
7. Run tests, run the app, smoke the main flows, compare perf baseline.
8. Update Dockerfiles (`mcr.microsoft.com/dotnet/aspnet:10.0`), CI `setup-dotnet`, hosting runtime.
`upgrade-assistant` is deprecated; GitHub Copilot app modernization exists, but the manual steps above are
deterministic and reviewable.

## Notable changes 8 -> 10 (check those that apply)
- .NET 9: `BinaryFormatter` removed; built-in OpenAPI (`Microsoft.AspNetCore.OpenApi`), Swashbuckle dropped
  from templates; `HybridCache`; `MapStaticAssets`; `System.Threading.Lock`; EF 9 throws on pending model
  changes when migrating (`PendingModelChangesWarning`) and takes a migration lock; LINQ `CountBy`/`AggregateBy`;
  `Task.WhenEach`.
- .NET 10 (LTS): C# 14; minimal API validation (`AddValidation`); OpenAPI 3.1 by default; SSE results;
  legacy `WebHostBuilder`/`IWebHost` APIs obsoleted in favor of `WebApplication`/`HostBuilder` (follow the
  ASPDEPR warning ids); EF 10 named query filters, `LeftJoin`/`RightJoin` operators, complex types to JSON,
  vector search (SQL Server); file-based apps (`dotnet run app.cs`); cookie auth for APIs returns 401/403
  instead of redirects for known API endpoints.
- Npgsql 8+: legacy timestamp behavior gone (UTC rules enforced); `NpgsqlDataSource` is the recommended entry.
- Package licensing changes (MediatR, AutoMapper, MassTransit, FluentAssertions): pinning old versions keeps
  them free but unmaintained; plan a replacement or buy the license.

## Upgrading packages in an existing repo
- `dotnet list package --outdated` -> upgrade minor/patch first (low risk), majors one at a time with tests.
- Prefer central package management (`Directory.Packages.props`) before a big upgrade: one place to bump.
- Transitive vulnerabilities: pin the fixed version in `Directory.Packages.props` (`CentralPackageTransitivePinningEnabled`).
