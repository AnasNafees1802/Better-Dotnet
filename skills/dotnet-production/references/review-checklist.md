# Review checklist (audits and PR reviews)

Go through in this order; the first sections carry the most risk. Cite `file:line` for every finding.

## 1. Security (Critical/High)
- [ ] Secrets in source, `appsettings*.json`, Dockerfiles, CI files, test files committed with real values.
- [ ] Endpoints/controllers without authorization and no fallback policy. List every `[AllowAnonymous]`.
- [ ] IDOR: queries by id without owner/tenant filter on user-owned data.
- [ ] Raw SQL built with concatenation/interpolation into `FromSqlRaw`/`ExecuteSqlRaw`/Dapper/ADO.
- [ ] JWT validation disabled (`ValidateIssuer = false`, `ValidateAudience = false`, `ValidateLifetime = false`,
      `RequireHttpsMetadata = false` outside dev, `SignatureValidator` returning the token unchecked).
- [ ] Weak password hashing; home-made crypto; `Random` for tokens/OTPs; ECB mode; static IVs.
- [ ] CORS `AllowAnyOrigin`/`SetIsOriginAllowed(_ => true)` with credentials.
- [ ] Developer exception page / detailed errors / `ex.Message` / stack traces returned in non-dev.
- [ ] Sensitive data in logs (tokens, passwords, PII, full request bodies).
- [ ] File upload/download path handling; SSRF in URL-fetching features; XML DTD; deserialization of types.
- [ ] Missing rate limiting on login/OTP/password reset; no lockout.
- [ ] Vulnerable or deprecated packages; out-of-support TFM.
- [ ] Multi-tenant isolation: tenant id from token, enforced in query filters, not from request body.
- [ ] Authorization inventory built (security.md): every route that takes a tenant/company id has an access
      check; sibling controllers checked against the one that has it; by-id queries carry a tenant predicate.
- [ ] Outbound OAuth: nonce/protected single-use `state`, identity never read from `state`, third-party
      tokens encrypted at rest.
- [ ] Webhooks: signature verified, event-id dedupe, out-of-order guard, non-2xx on failure, fail closed.
- [ ] `docker-compose*.yml` / k8s manifests: published DB/Redis/admin ports (Docker bypasses ufw), Redis
      without a password, Keycloak `start-dev`, "defaults are production" secrets, containers as root.
- [ ] Startup code that mutates or deletes data (seed cleanups, backfills) beyond `MigrateAsync`.

## 2. Data integrity (High)
- [ ] Read-modify-write on balances/stock/counters without atomic update or concurrency token.
- [ ] Check-then-insert uniqueness without a DB unique constraint.
- [ ] Multiple `SaveChanges` that must be atomic without a transaction; transaction + retry strategy without
      execution strategy wrapper.
- [ ] `float`/`double` for money; missing precision on `decimal`.
- [ ] Local time (`DateTime.Now`) stored or compared; mixed UTC/local.
- [ ] Auto-migration on startup in multi-instance production; destructive migrations unreviewed.
- [ ] Domain events/integration messages published outside the DB transaction (lost or phantom events).

## 3. Reliability (High/Medium)
- [ ] Sync over async (`.Result`, `.Wait()`, `GetAwaiter().GetResult()`), `async void`.
- [ ] Missing `CancellationToken` propagation to EF/HttpClient.
- [ ] Scoped services captured by singletons/hosted services; DbContext shared across threads.
- [ ] `new HttpClient()`; outbound calls without timeout/resilience.
- [ ] Swallowed exceptions (`catch {}`), `throw ex;`, catch-all that hides failures from callers.
- [ ] Background loops that die on first exception; fire-and-forget `Task.Run` with scoped deps.
- [ ] No health checks or liveness checks hitting the DB.
- [ ] Options not validated at startup; config read via magic strings deep in code.

## 4. Performance (Medium)
- [ ] Unpaged list endpoints; client-controlled page size without max.
- [ ] N+1 queries; `Include` chains for read models; tracking queries on read paths.
- [ ] Filtering/sorting in memory after `ToList()`; `Count() > 0`.
- [ ] Missing indexes for frequent filters (check migrations / model config).
- [ ] String interpolation in logging; exceptions for control flow; large allocations per request.
- [ ] Caching absent on hot, rarely-changing reads (or present without invalidation).

## 5. API design (Medium/Low)
- [ ] Entities exposed in API responses or bound from requests.
- [ ] Inconsistent error format (not ProblemDetails); 500s for expected business failures.
- [ ] Wrong status codes (200 for create, 500 for conflict, 404 for validation).
- [ ] No versioning strategy for public APIs; breaking changes to contracts.
- [ ] No OpenAPI or OpenAPI not matching reality.

## 6. Maintainability (Low, but compounding)
- [ ] Nullable disabled; warnings ignored; no analyzers; no `.editorconfig`; no central package management.
- [ ] God classes/services, business logic in controllers, anemic domain where rules exist.
- [ ] Generic repository + unit of work wrappers over EF adding no value.
- [ ] Interfaces with one implementation everywhere; deep inheritance.
- [ ] Dead code, commented-out code, TODOs without tickets.
- [ ] Tests: absent, mock-heavy without integration tests, InMemory provider, flaky timing.
- [ ] Commercially licensed packages (MediatR 13+, AutoMapper 15+, MassTransit 9+, FluentAssertions 8+):
      confirm the license is in place.

## Output format
```
| # | Severity | Area | Location | Finding | Impact | Fix |
```
Then: top 5 actions ordered by risk reduction per effort, quick wins (< 1 hour), and what you verified vs
what you inferred.
