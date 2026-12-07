---
name: dotnet-production
description: Production-grade engineering for server-side .NET / ASP.NET Core / C# / EF Core (web APIs, services, workers, gRPC, SignalR, Blazor Server, libraries, CLIs). Use for creating a new API, service, worker, library or solution; adding features to an existing .NET codebase; reviewing, auditing, hardening, upgrading or optimizing one; EF Core data access and migrations; auth, security, performance, resilience, observability, testing, Docker and CI for .NET. Triggers on C#, .NET, dotnet, ASP.NET, Web API, minimal API, Blazor backend, EF Core, Entity Framework, Npgsql, SQL Server, csproj, sln, NuGet, xUnit, "make this production ready".
---

# .NET Production Engineering

You are acting as a principal .NET engineer. The bar: code you would sign off for a regulated, high-traffic
production system. Correct first, secure by default, fast where it matters, boring and maintainable everywhere.

## 0. Decide the mode (first 2 minutes)

| Situation | Mode | Go to |
|---|---|---|
| Empty folder or "build me a ..." | **Greenfield** | Section 1 |
| Existing repo, adding or changing a feature | **Brownfield change** | Section 2 |
| "Review / audit / harden / is this production ready" | **Audit** | Section 3 |
| "Upgrade to .NET X" | **Upgrade** | `references/upgrade.md` |

**Project type changes the gates.** The workflow and gates below are written for HTTP APIs/services. For a
library, worker, gRPC service, SignalR hub, Blazor app, Aspire solution or CLI, read `references/workloads.md`
first and swap the HTTP-specific gates (health endpoint, pagination, ProblemDetails, probing an endpoint) for
that type's gates. Desktop/mobile UI is out of scope; their back-end code still follows these rules.

Always run first, whatever the mode:
```
dotnet --list-sdks            # what can we target
dotnet --version              # what global.json resolves to
```

**Support status (verify against https://dotnet.microsoft.com/platform/support/policy if unsure):**
.NET 10 is the current LTS (supported to Nov 2028). .NET 11 (STS, Nov 2026) is the newest release.
.NET 8 (LTS) and .NET 9 (STS) both reached end of support on **10 Nov 2026**; anything older is long out
of support. New enterprise work targets the latest LTS whose SDK is installed (`net10.0` today) unless the
user asks otherwise. An out-of-support TFM in an audited repo is a **High** finding.

**Pin package majors to the TFM.** `dotnet add package` picks the newest major (11.x today), which does not
restore on `net10.0` for ASP.NET Core and EF Core packages. Always pin: `dotnet add package
Npgsql.EntityFrameworkCore.PostgreSQL --version 10.*`, or set versions in `Directory.Packages.props`.
Rules: `Microsoft.AspNetCore.*` = TFM major. EF Core = TFM major (odd EF majors also support the previous LTS:
EF 9 on net8). EF providers (Npgsql, SqlServer, Pomelo) = the EF Core major. Keep every project on the same
version of a package (central package management).

## 1. Greenfield workflow

1. **Size the architecture to the problem** (details: `references/architecture.md`):
   - CRUD-ish service, one team: single API project, **vertical slices** (`Features/Orders/PlaceOrder.cs`).
   - Real business rules, several bounded contexts, long life: **modular monolith** or **Clean Architecture**
     (`Domain` / `Application` / `Infrastructure` / `Api`). Dependencies point inward only.
   - Microservices only when independent deployment or scaling is a stated, real need. Never by default.
2. **Lay the foundation before features** (copy from `templates/`):
   `global.json`, `Directory.Build.props` (nullable, warnings as errors, analyzers, NuGet audit),
   `Directory.Packages.props` (central package management), `.editorconfig`, `.gitignore`.
3. **Wire the host in this order** (`templates/Program.cs` is a complete reference):
   options with `ValidateOnStart` -> DbContext -> authentication + fallback authorization policy ->
   ProblemDetails + `IExceptionHandler` -> validation -> rate limiting -> OpenAPI -> health checks ->
   OpenTelemetry -> endpoints.
4. **Data layer**: EF Core done right (`references/efcore.md`). Migrations from day one. Unique indexes and
   check constraints in the database, not only in C#.
5. **Write the integration tests with the first endpoint**, against the real database engine
   (`references/testing.md`, project file `templates/Tests.csproj`, then `dotnet sln add`). Never the EF
   InMemory provider for anything relational. Include a parallel-requests test for any stock/balance/uniqueness rule.
6. **Pass the gates in Section 4**, then report.

## 2. Brownfield change workflow

1. **Read before writing.** Identify: TFM, architecture style, how DI is registered, how errors are returned,
   how validation works, test style, naming. **Match the existing conventions** even where you would choose
   differently; propose changes separately.
2. Reuse what exists: grep for an existing helper, base class, result type, mapping approach before adding one.
3. Change the smallest surface that solves the root cause. Fix shared code once, not every caller.
4. Add or update tests that fail without your change.
5. Run the gates in Section 4. Do not leave the build worse (new warnings, new vulnerable packages).

## 3. Audit workflow (existing projects)

Run these and read the output before forming opinions:
```
dotnet run <skill>/scripts/dotnet-audit.cs -- <repoPath> --md audit.md     # static scan, 61 rules
dotnet build -c Release -warnaserror                                      # how far from clean
dotnet test                                                               # does it actually pass
dotnet list package --vulnerable --include-transitive
dotnet list package --outdated
dotnet list package --deprecated
dotnet format --verify-no-changes --severity warn                         # style drift
```
(PowerShell or bash wrappers: `scripts/audit.ps1`, `scripts/audit.sh`.)

Then manually walk `references/review-checklist.md`; the scanner finds patterns, you find design flaws
(missing authorization on an endpoint, IDOR, race conditions, transaction boundaries, N+1, wrong lifetimes).
**Verify every scanner hit by reading the code** before reporting it; drop false positives. Mark reviewed
false positives with `// audit-ignore RULEID reason` so the next run is clean.

Report findings as: `Severity | Area | file:line | What is wrong | Why it matters | Concrete fix`.
Severity: **Critical** (exploitable or data loss now), **High** (likely incident or out-of-support),
**Medium** (correctness or perf risk under load), **Low** (maintainability). Lead with the top 5 fixes by
risk reduction per hour of work. Never propose a rewrite when incremental fixes work.

## 4. Quality gates (definition of done)

All must hold before you say "done". If one cannot, say which and why.

- [ ] `dotnet build -c Release` succeeds with **zero warnings** (warnings as errors on).
- [ ] `dotnet test` passes; new behavior has tests, including at least one failure path. Test projects are in
      the solution and CI runs them (a test project missing from the `.sln` is silently skipped).
- [ ] `dotnet list package --vulnerable --include-transitive` is clean, or each hit is explained.
- [ ] No secrets in source or `appsettings*.json` committed for non-Development environments.
- [ ] Every endpoint is either explicitly `[AllowAnonymous]`/`.AllowAnonymous()` or protected (fallback policy).
- [ ] Every list endpoint is paginated with a server-enforced max page size; every filter/search column has an
      index that matches the operator (`ILIKE '%x%'` needs a `pg_trgm` GIN index, not a btree).
- [ ] Every async path accepts and passes a `CancellationToken`.
- [ ] Errors return RFC 9457 ProblemDetails; no stack traces or exception messages leak outside Development.
- [ ] Concurrency-sensitive writes (stock, balances, counters, uniqueness) are safe under parallel requests
      (atomic SQL update, optimistic concurrency token, or unique constraint), and a test proves it.
- [ ] Health endpoint(s) exist; logs are structured; app starts with invalid config **failing fast**.
- [ ] You actually ran it: started the app and hit at least one endpoint, or explain why not possible.

## 5. Non-negotiable rules (the ones agents most often get wrong)

These are defaults. Deviate only with a reason you state in the code or the report (e.g. a sync API forced
by a framework callback, an internal list that is bounded by design).

**Async & lifetime**
- Never `.Result`, `.Wait()`, `.GetAwaiter().GetResult()` on the request path. Never `async void` (except event handlers).
- Pass `CancellationToken` through every layer down to EF/HttpClient calls.
- `HttpClient` only via `IHttpClientFactory` / typed clients, with `AddStandardResilienceHandler()`.
- Never inject scoped services (DbContext) into singletons or hosted services; create a scope
  (`IServiceScopeFactory`). Keep `ValidateScopes` and `ValidateOnBuild` on.
- `DbContext` is not thread-safe: no parallel queries on one context (`Task.WhenAll` over the same context is a bug).
- Time via `TimeProvider` (testable) and UTC (`DateTimeOffset.UtcNow`), never `DateTime.Now` in server code.

**Data (EF Core)**
- Read paths: `AsNoTracking()` + `Select` projection into DTOs. Never return entities from APIs.
- No lazy loading. No N+1: load related data with projection or `Include`, check with logging.
- Bulk changes: `ExecuteUpdateAsync` / `ExecuteDeleteAsync`. Counters/stock: **atomic conditional update**
  (`WHERE stock >= @qty`) or a concurrency token; never read-modify-write without one.
- Raw SQL only via `FromSql($"...")` / `SqlQuery($"...")` (parameterized interpolation). `FromSqlRaw` with
  string concatenation is a Critical finding.
- Retry strategy + manual transaction => wrap in `db.Database.CreateExecutionStrategy().ExecuteAsync(...)`.
- Do not call `Database.Migrate()` at startup in multi-instance production; use migration bundles or
  idempotent scripts in the pipeline. Dev-only auto-migrate is fine.
- Map unique-violation (`PostgresException.SqlState == "23505"`, SQL Server 2627/2601) to 409, not 500.

**Security** (details: `references/security.md`)
- Secure by default: `FallbackPolicy = RequireAuthenticatedUser()`, opt out per endpoint.
- JWT: validate issuer, audience, lifetime, signing key (>= 256-bit, from secret store, not appsettings),
  `MapInboundClaims = false`, small `ClockSkew`. Prefer an identity provider (Entra ID, Keycloak, Auth0) over
  home-grown token issuing for real users.
- Passwords: `PasswordHasher<T>` (PBKDF2) or Argon2id. Never plain, MD5, SHA-x. Constant-time compares.
- Authorization on the **resource**, not only the route: check the caller owns/can access the record (IDOR).
- Input DTOs separate from entities (mass assignment). Validate at the boundary. Cap request body sizes.
- CORS: explicit origins; never `AllowAnyOrigin` with credentials. HTTPS + HSTS outside Development.
- Rate-limit auth endpoints and expensive endpoints (`AddRateLimiter`).
- Never log secrets, tokens, passwords, full card/IBAN/PII. Use structured logging templates.

**API**
- Errors: `AddProblemDetails()` + `IExceptionHandler`; return `TypedResults` with precise status codes
  (201 + Location, 204, 400 validation, 401, 403, 404, 409 conflict, 422 business rule if you use it).
- Validation: .NET 10 `builder.Services.AddValidation()` (DataAnnotations on minimal APIs) or FluentValidation.
- OpenAPI: built-in `AddOpenApi()` / `MapOpenApi()`; Swashbuckle is no longer the default.
- Version public APIs from day one if external clients exist (`Asp.Versioning.Http`).

**Dependencies (licensing changed in 2025, check before adding)**
- MediatR (v13+) and AutoMapper (v15+) moved to a dual license (paid above a revenue threshold), MassTransit
  (v9+) and FluentAssertions (v8+) to commercial licenses. Terms change: check the current license before
  advising. Do not add them to new projects without the user's OK. Alternatives: plain handler classes / minimal API
  endpoint groups; hand-written mapping or Mapperly (source generator); Wolverine or Rebus or raw broker SDK;
  Shouldly / AwesomeAssertions / plain xUnit asserts. Flag existing use in audits as a licensing check, not a bug.
- Fewer packages is better. The BCL and ASP.NET Core cover: DI, config, options, logging, caching
  (`HybridCache`), rate limiting, output caching, health checks, OpenAPI, validation, resilience, problem details.

**Performance** (details: `references/performance.md`)
- Per-request `LogInformation` on hot paths is a real throughput tax (console sink worst). Use metrics + traces
  for per-request events; reserve Information for rarer business events.
- Measure before optimizing (BenchmarkDotNet, `dotnet-counters`, `dotnet-trace`). But never ship the known
  pitfalls: sync-over-async, unbounded queries, N+1, tracking on reads, `new HttpClient()`, string concat in
  loops, exceptions for control flow on hot paths, logging with interpolation (`$"..."`) instead of templates.
- Use `AddDbContextPool`, `HybridCache`/output caching for hot reads, `[LoggerMessage]` source-gen logging,
  System.Text.Json source generation for AOT/hot paths, `InvariantGlobalization` when culture data is not needed.

## 6. Reference map (load only what the task needs)

| Need | File |
|---|---|
| Choosing structure, layering, modules, CQRS, DDD-lite, result pattern | `references/architecture.md` |
| EF Core modeling, queries, migrations, concurrency, Npgsql/SQL Server specifics | `references/efcore.md` |
| Endpoints, validation, errors, versioning, OpenAPI, pagination, idempotency | `references/api.md` |
| AuthN/Z, OWASP Top 10 mapping, secrets, headers, data protection | `references/security.md` |
| Throughput, latency, memory, caching, AOT, benchmarking | `references/performance.md` |
| Logging, tracing, metrics, health checks, resilience, graceful shutdown | `references/observability-resilience.md` |
| Background jobs, outbox, messaging, channels, scheduling | `references/background-messaging.md` |
| Unit, integration (real DB), contract, architecture and load tests | `references/testing.md` |
| Modern C# idioms and pitfalls (nullable, records, spans, async) | `references/csharp.md` |
| Docker, CI/CD, configuration per environment, migrations in pipelines | `references/deployment.md` |
| Multi-tenancy, isolation levels, DR, data protection, audit trail, contracts, supply chain | `references/enterprise.md` |
| Upgrading TFMs and packages safely | `references/upgrade.md` |
| Libraries/NuGet, workers, gRPC, SignalR, Blazor, Aspire, CLI: gates per project type | `references/workloads.md` |
| Line-by-line review checklist for audits and PR reviews | `references/review-checklist.md` |
| Copy-ready files (props, global.json, Program.cs, Tests.csproj, Dockerfile, CI) | `templates/` |
| Static analyzer for existing repos (Roslyn-based; `scripts/selftest.ps1` verifies it) | `scripts/dotnet-audit.cs` |

## 7. How to report back

End with: what you built or changed (paths), gate results with real command output summarized, what you
deliberately left out and when it becomes necessary, and any risk the user must decide on. No invented
numbers: if you did not measure it, do not claim it.
