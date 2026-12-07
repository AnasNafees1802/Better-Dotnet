# Enterprise concerns: tenancy, data, compliance, contracts, supply chain

Load this for multi-tenant SaaS, regulated data (finance, health, PII), systems with many API consumers, or
anything that needs an audit trail or disaster recovery plan.

## Multi-tenancy
**Resolve the tenant once, from a trusted source** (token claim `tid`/`org_id`, or host name mapped server-side),
never from a request body or query string. Put it in a scoped `ITenantContext`.

| Isolation model | When | Notes |
|---|---|---|
| Shared tables + `TenantId` column | Many small tenants | Cheapest; needs enforced filtering (below) |
| Schema per tenant | Tens to hundreds of tenants, some customization | Migrations run per schema; connection reuse harder |
| Database per tenant | Large/regulated tenants, data residency | Strongest isolation; per-tenant connection strings, migration fan-out |

Shared-table enforcement, defense in depth:
1. EF global query filter: `modelBuilder.Entity<Invoice>().HasQueryFilter(i => i.TenantId == _tenant.Id)`.
   The filter captures a **field of the DbContext instance**; with `AddDbContextPool` set it per lease
   (implement `IResettableService` or set it in a factory) or the next request sees the previous tenant.
   Safer default for multi-tenant: `AddDbContext` (no pooling) or `IDbContextFactory` that sets the tenant.
2. Stamp `TenantId` on insert in a `SaveChangesInterceptor`; reject modifications where it differs.
3. Postgres **row-level security** as the backstop: `ALTER TABLE invoices ENABLE ROW LEVEL SECURITY;
   CREATE POLICY tenant_isolation ON invoices USING (tenant_id = current_setting('app.tenant_id')::uuid);`
   and `SET app.tenant_id` per connection via a `DbConnectionInterceptor` (careful with PgBouncer transaction
   mode: use `SET LOCAL` inside the transaction). The app role must not own the tables or have `BYPASSRLS`.
4. Every cache key, blob path, message, background job and log scope carries the tenant id.
5. Unique indexes include `TenantId` (`(tenant_id, sku)`), otherwise tenants collide.
6. **Cross-tenant tests**: create tenants A and B, act as A, assert every endpoint returns 404 for B's ids.
   Run this suite on every endpoint, it is the IDOR test for SaaS.
`IgnoreQueryFilters()` only in audited admin paths.

## Transactions, isolation, deadlocks
- Default isolation: Postgres and SQL Server use Read Committed. It allows non-repeatable reads and lost
  updates under read-modify-write; use atomic updates, concurrency tokens or `FOR UPDATE` (see efcore.md).
- `Serializable` (Postgres SSI) gives true isolation but aborts with SQLSTATE `40001`; retry the whole unit.
  Deadlocks are `40P01` (Postgres) / error 1205 (SQL Server); Npgsql's and SqlClient's EF retry strategies
  treat these as transient, so the whole operation must be replayable.
- SQL Server: enable `READ_COMMITTED_SNAPSHOT` for new databases to avoid reader/writer blocking.
- Keep transactions short; never call HTTP services or wait for users inside one.
- Lock ordering: touch rows in a consistent order (sort by id) to avoid deadlocks.
- Long reports run on a read replica or with `AsNoTracking` + streaming, not in OLTP transactions.

## Connections and capacity
- Pool size x instances < `max_connections` minus admin headroom. Measure pool waits (`Npgsql` metrics:
  `db.client.connections.pending_requests`).
- Timeouts: command timeout (default 30 s) shorter than the HTTP request timeout; cancellation tokens flow
  into queries so abandoned requests release connections.
- Big tables: partition by time (`PARTITION BY RANGE (created_at)`) for retention and vacuum efficiency;
  index per partition; EF maps the parent table transparently.

## Backups and disaster recovery
- Define RPO/RTO with the business. Managed Postgres/SQL: point-in-time restore enabled with retention that
  matches RPO; cross-region copies if RTO demands.
- **Restore drills** on a schedule (restore into a scratch environment, run smoke tests, record the time).
  An untested backup is a hope.
- Migrations are part of DR: you must be able to deploy the app version that matches a restored schema.

## Data protection and compliance
- Classify data (public, internal, confidential, restricted/PII/financial). Tag DTO properties
  (`Microsoft.Extensions.Compliance.Classification`) and enable redaction in logs.
- Encryption: TLS everywhere (including to the database: `SSL Mode=VerifyFull` for Postgres in prod);
  storage encryption from the platform; column-level encryption (Always Encrypted, pgcrypto, or app-level
  envelope encryption with a KMS) for the most sensitive fields. Keys live in a KMS/Key Vault with rotation.
- ASP.NET Core Data Protection keys: shared persistent store + key encryption at rest
  (`PersistKeysToAzureBlobStorage(...).ProtectKeysWithAzureKeyVault(...)`, or the AWS/Redis/EF equivalents).
- Retention and deletion: a documented retention period per data class; scheduled purge jobs; right-to-erasure
  paths that cover backups policy, search indexes, caches, analytics copies.
- **Audit trail** for sensitive actions (who, what, when, before/after, from where): append-only table written in
  the same transaction (interceptor), no UPDATE/DELETE grants for the app role, optionally hash-chained rows or
  shipped to WORM storage for tamper evidence. Never audit-log secrets.
- Money: `decimal`, explicit currency, rounding rules from the domain (banker's vs away-from-zero), ledger
  entries immutable (corrections are new entries), reconcile totals.

## Contracts and compatibility
- OpenAPI document generated at build (`Microsoft.Extensions.ApiDescription.Server` writes it to disk) and
  diffed in CI against the last release (oasdiff or similar) to block breaking changes.
- Consumer-driven contract tests (Pact) when several teams consume the API.
- Messages: schema versioning (additive only), a schema registry for Kafka/Avro/Protobuf, compatibility checks in CI.
- Deprecation policy: `Deprecation` and `Sunset` headers, documented timelines.

## Identity for workloads and browsers
- Service-to-service: managed/workload identity (Azure Managed Identity, AWS IAM roles for service accounts,
  GCP Workload Identity) instead of stored secrets; OAuth client credentials with short-lived tokens otherwise.
- SPAs: prefer the **BFF pattern** (server-side OIDC, HttpOnly SameSite cookie to the SPA, tokens never in the
  browser; Duende BFF or YARP + cookie auth). If tokens must live in the browser, use auth code + PKCE, short
  lifetimes, no localStorage for refresh tokens.
- Cookie-authenticated APIs need antiforgery protection for state-changing requests (SameSite alone is not
  enough for all browsers/subdomains).
- SSRF hardening beyond allow-lists: resolve DNS yourself and reject private/link-local/metadata ranges
  (169.254.169.254, fd00::/8), pin the resolved IP for the connection (DNS rebinding), disable redirects or
  re-validate each hop.

## Supply chain
- Lock files + `--locked-mode`, package source mapping, NuGet audit as error (Directory.Build.props).
- SBOM per build (`Microsoft.Sbom.DotNetTool` or `dotnet CycloneDX`), attached to releases.
- Signed, provenance-attested artifacts and images (GitHub artifact attestations / Sigstore cosign);
  deploy only images from your registry by digest.
- Dependabot or Renovate for updates, grouped, with the test suite as the gate.
- Secrets scanning in CI (gitleaks / GitHub secret scanning) and pre-commit.
