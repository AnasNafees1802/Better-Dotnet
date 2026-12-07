# Deployment, configuration, CI/CD

## Containers
Option A, no Dockerfile: SDK container publishing
```
dotnet publish src/Store.Api -c Release /t:PublishContainer -p ContainerRepository=store-api \
  -p ContainerBaseImage=mcr.microsoft.com/dotnet/aspnet:10.0-noble-chiseled
```
Option B: `templates/Dockerfile` (multi-stage, restore layer cached, non-root, chiseled runtime).

Rules: non-root user (`USER $APP_UID`, built into .NET 8+ images), port 8080 (default since .NET 8), no SDK in
the runtime image, no secrets in layers or build args, `.dockerignore` excludes bin/obj/.git/secrets,
read-only root filesystem where possible, pin image tags (and digests for regulated environments).

## Configuration per environment
Precedence (last wins): appsettings.json -> appsettings.{Environment}.json -> user secrets (Development)
-> environment variables (`ConnectionStrings__Default`, `Jwt__SigningKey`) -> command line.
- Production values come from env vars / secret store, never from a committed `appsettings.Production.json`
  containing secrets.
- `ASPNETCORE_ENVIRONMENT=Production` by default when unset; never ship with Development.
- Validate options at startup (`ValidateOnStart`).

## Database migrations in the pipeline
```
dotnet ef migrations bundle -p src/Store.Infrastructure -s src/Store.Api -o efbundle --self-contained -r linux-x64
./efbundle --connection "$DB_CONNECTION"          # run once, before rolling out the new app version
```
Or `dotnet ef migrations script --idempotent -o migrate.sql` reviewed by a DBA for regulated systems.

## CI (GitHub Actions) essentials
See `templates/ci.yml`. Steps: checkout -> setup-dotnet (from global.json) -> restore (locked mode) ->
format check -> build Release (warnings as errors) -> test with real Postgres service container ->
vulnerable package check -> publish artifact/container -> (CD) migrate -> deploy -> smoke test.

## Kubernetes / app platforms
- Probes: liveness `/health/live`, readiness `/health/ready`, startup probe for slow boots.
- Resources: set CPU/memory requests; .NET respects container limits (GC heap hard limit 75% of memory limit).
- `terminationGracePeriodSeconds` > app shutdown timeout; `preStop` sleep for LB drain.
- Horizontal scaling assumes statelessness: no in-memory sessions, Data Protection keys shared,
  distributed cache for shared state, rate limits at the gateway.
- Behind ingress: `ForwardedHeaders` configured with known proxies/networks.

## Release safety
Feature flags for risky changes, expand/contract migrations, canary or blue-green where available,
automatic rollback on failed smoke test or SLO burn.
