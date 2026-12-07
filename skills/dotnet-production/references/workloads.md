# Other .NET workloads: what changes

The core rules (async, EF, security, testing, build hygiene) apply everywhere. This file says which HTTP-API
gates to drop or replace per project type.

## Reusable libraries / NuGet packages
- Multi-target only what consumers need (`net10.0;net8.0` or `netstandard2.0` for broad reach); test every TFM.
- Public API is a contract: `Microsoft.CodeAnalysis.PublicApiAnalyzers` (PublicAPI.Shipped/Unshipped.txt) and
  `<EnablePackageValidation>true</EnablePackageValidation>` with `<PackageValidationBaselineVersion>` to block
  breaking changes. Semantic versioning.
- `ConfigureAwait(false)` on every await (CA2007 on), no `.Result`, accept `CancellationToken`, no static mutable
  state, no logging framework choice forced on consumers (`ILogger<T>` abstractions only, `NullLogger` default).
- Trimming/AOT: `<IsAotCompatible>true</IsAotCompatible>` (turns on trim/AOT analyzers); annotate reflection with
  `[DynamicallyAccessedMembers]`, `[RequiresUnreferencedCode]`.
- Packaging: SourceLink (built into the .NET 8+ SDK for GitHub/Azure Repos), `<IncludeSymbols>` + snupkg,
  deterministic CI builds, README + license expression in the package, signed packages if required.
- Strong naming only when consumers require it.
- Gates replaced: no health/pagination/ProblemDetails; instead API compatibility check, all TFMs tested, package
  validation passes.

## Worker services / background processors
`Host.CreateApplicationBuilder` + `BackgroundService` (see background-messaging.md).
- Gates: graceful shutdown honoring the stopping token, per-iteration exception handling, idempotent message
  handling, poison/dead-letter path, metrics for lag and failures, a health signal (health check publisher, a
  TCP/HTTP liveness endpoint, or the orchestrator's process check).
- No HTTP API gates unless it exposes HTTP.

## gRPC services
- `Grpc.AspNetCore`; contracts in `.proto` are the public API: field numbers never reused, additive changes only,
  `buf breaking` (or similar) in CI.
- Errors: `RpcException` with proper `StatusCode` (NotFound, InvalidArgument, FailedPrecondition, AlreadyExists),
  rich details via `Google.Rpc.Status` if needed; never exception messages from internals.
- Deadlines: clients always set a deadline; servers honor `context.CancellationToken`.
- Auth: same JWT bearer + fallback policy; interceptors for cross-cutting concerns.
- Health: `Grpc.AspNetCore.HealthChecks` (gRPC health protocol). Paging via page tokens in messages.
- gRPC-Web or JSON transcoding only when browsers/REST clients need it.

## SignalR / real-time
- Authenticate the hub (`[Authorize]`); with JWT, read the token from the `access_token` query string only for the
  hub path (`OnMessageReceived`), and keep it out of logs.
- Authorize group joins (users can request any group name).
- Scale-out: Azure SignalR Service or Redis backplane; sticky sessions otherwise.
- Bound message size (`MaximumReceiveMessageSize`) and rate; never trust client-sent user ids.

## Blazor (Server / Web App with interactive server)
- Circuit state is per user in server memory: no secrets in components, no singleton per-user state, dispose
  `DbContext` per operation (`IDbContextFactory<T>`, never a scoped context held for a circuit's lifetime).
- Authorization in components (`[Authorize]`, `AuthorizeView`) AND in the services they call.
- Antiforgery is on by default for forms; keep it. Detailed circuit errors only in Development.
- WebAssembly: everything in the browser is public; call your API with tokens via the BFF pattern (enterprise.md).

## .NET Aspire (multi-service local orchestration and cloud deployment)
- AppHost project wires services, databases, caches; ServiceDefaults project gives OpenTelemetry, health checks,
  resilience and service discovery in one `builder.AddServiceDefaults()` call. Prefer it for new multi-service
  solutions; it does not replace production infrastructure decisions (azd/Kubernetes manifests are generated
  starting points, review them).
- Integrations (`Aspire.Npgsql.EntityFrameworkCore.PostgreSQL`, etc.) add health checks and telemetry; keep the
  same EF rules.

## CLI tools
- `System.CommandLine` (or Spectre.Console.Cli); exit codes (0 success, non-zero per failure class); write data
  to stdout and diagnostics to stderr; `--json` output for automation; cancel on Ctrl+C via `CancellationToken`.
- Ship as a .NET tool (`<PackAsTool>true</PackAsTool>`) or a single-file / Native AOT executable.
- Gates replaced: tests for argument parsing and exit codes; no HTTP gates.

## Out of scope for this skill
Desktop (WPF, WinForms, WinUI), mobile (.NET MAUI) and game (Unity) UI concerns. The C#, async, data and
security rules still apply to their back-end code.
