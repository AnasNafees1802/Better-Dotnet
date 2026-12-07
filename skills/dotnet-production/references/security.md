# Security for ASP.NET Core

## Secure-by-default host

```csharp
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(o =>
    {
        o.MapInboundClaims = false;                         // keep "sub", "role" as issued
        o.Authority = cfg["Auth:Authority"];                // external IdP: keys fetched + rotated via OIDC metadata
        o.Audience = cfg["Auth:Audience"];
        o.TokenValidationParameters = new()
        {
            ValidateIssuer = true, ValidateAudience = true, ValidateLifetime = true,
            ValidateIssuerSigningKey = true, ClockSkew = TimeSpan.FromSeconds(30),
            NameClaimType = "sub", RoleClaimType = "role",
        };
    });

builder.Services.AddAuthorizationBuilder()
    .SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build())  // deny by default
    .AddPolicy("orders:write", p => p.RequireClaim("scope", "orders.write"));
```
Public endpoints opt out with `.AllowAnonymous()`. That way a forgotten attribute fails closed.

### Issuing your own JWTs (only for service-local auth, demos, or machine clients)
- Signing key: >= 32 random bytes (HS256) from a secret store / env var / user-secrets, never committed.
  Validate presence and length at startup (`ValidateOnStart`). Prefer RS256/ES256 with key rotation (`kid`).
- Short access token lifetime (5-15 min). Refresh tokens: random, stored hashed, rotated on use, revocable.
- Include `iss`, `aud`, `exp`, `nbf`, `iat`, `jti`, `sub`. Never put secrets or PII in claims (JWT is readable).
- For real end users prefer an IdP (Entra ID, Keycloak, Auth0, Cognito) or ASP.NET Core Identity +
  `MapIdentityApi`. Home-grown login flows miss lockout, MFA, reset, breach detection.

### Passwords and credentials
- `PasswordHasher<TUser>` (PBKDF2-HMAC-SHA512, 100k iterations in .NET 8+) or Argon2id. Never plain/MD5/SHA.
- Compare secrets with `CryptographicOperations.FixedTimeEquals`.
- Same response and similar timing for "unknown user" and "wrong password". Lockout / rate limit login.
- API keys: store a hash, compare in constant time, scope them, allow rotation.

## OWASP API Top 10 mapping

| Risk | What to do in .NET |
|---|---|
| API1 Broken object level authz (IDOR) | Every query for a user-owned record filters by owner/tenant: `Where(o => o.Id == id && o.CustomerId == userId)`. Return 404 (not 403) to avoid enumeration. Resource-based `IAuthorizationService.AuthorizeAsync(user, resource, policy)` for complex rules. Multi-tenant: global query filter on TenantId. |
| API2 Broken authentication | Fallback policy, IdP, validated JWT params, rate-limited login, no tokens in URLs/logs. |
| API3 Broken property level authz / mass assignment | Separate request DTOs; never bind directly to entities; response DTOs that omit internal fields. |
| API4 Unrestricted resource consumption | Max page size, `MaxRequestBodySize`, `[RequestSizeLimit]`, rate limiter, timeouts (`AddRequestTimeouts`), limits on array lengths in DTOs, query complexity limits. |
| API5 Broken function level authz | Policies per operation (admin endpoints in a group with `.RequireAuthorization("admin")`). |
| API6 Sensitive business flows | Rate limits / idempotency keys on checkout, signup, OTP. |
| API7 SSRF | Never fetch user-supplied URLs blindly. Allow-list hosts, block private ranges, disable redirects, use a named HttpClient. |
| API8 Security misconfiguration | HTTPS + HSTS, no Developer Exception Page outside Dev, explicit CORS, security headers, no verbose errors. |
| API9 Improper inventory | OpenAPI document generated from code, versioning, remove dead endpoints. |
| API10 Unsafe consumption of APIs | Validate third-party responses; timeouts + resilience; treat them as untrusted input. |

## Injection
- EF LINQ is parameterized. Raw SQL: `FromSql($"... {value}")` / `ExecuteSql($"...")` (interpolated = parameters).
  `FromSqlRaw("..." + value)` or `$"..."` passed to a `Raw` method = SQL injection.
- Dapper: always parameters (`new { id }`), never string-built SQL. Dynamic ORDER BY: allow-list column names.
- No `Process.Start` with user input; no `XmlDocument` with DTD processing on untrusted XML
  (`DtdProcessing.Prohibit`); no `BinaryFormatter` (removed in .NET 9); no `TypeNameHandling.All` in Newtonsoft.
- Path traversal: generate server-side file names (GUID) and never use client names as paths. If you must
  accept a relative path: reject rooted input, resolve `var full = Path.GetFullPath(Path.Combine(root, name))`,
  then require `!Path.GetRelativePath(root, full).StartsWith("..") && !Path.IsPathRooted(Path.GetRelativePath(root, full))`.
  A plain `StartsWith(root)` check is wrong (`/srv/files-evil` starts with `/srv/files`). Decide a symlink policy
  (reject links inside upload roots).

## Headers, transport, CORS

```csharp
if (!app.Environment.IsDevelopment()) { app.UseExceptionHandler(); app.UseHsts(); }
app.UseHttpsRedirection();   // skip if TLS terminates at a proxy that already redirects
app.Use(async (ctx, next) =>
{
    var h = ctx.Response.Headers;
    h["X-Content-Type-Options"] = "nosniff";
    h["X-Frame-Options"] = "DENY";
    h["Referrer-Policy"] = "no-referrer";
    h["Content-Security-Policy"] = "default-src 'none'; frame-ancestors 'none'";   // API-only
    await next();
});
```
- Behind a reverse proxy/load balancer: `UseForwardedHeaders` with `KnownProxies`/`KnownNetworks` configured,
  otherwise scheme/IP are wrong (and rate limiting by IP breaks).
- CORS: `policy.WithOrigins(configuredOrigins).WithMethods(...).WithHeaders(...)`. `AllowAnyOrigin()` +
  `AllowCredentials()` is rejected by the framework; `SetIsOriginAllowed(_ => true)` + credentials is the
  same hole in disguise and is Critical.
- Cookies (if used): `Secure`, `HttpOnly`, `SameSite=Lax/Strict`, antiforgery for form posts.
- `server` header: `builder.WebHost.ConfigureKestrel(k => k.AddServerHeader = false)`.

## Secrets
- Development: `dotnet user-secrets`. Production: Azure Key Vault / AWS Secrets Manager / GCP Secret Manager /
  Kubernetes secrets via env vars. Managed identity over connection-string passwords where possible.
- `appsettings.json` holds shape and non-secret defaults only. A password, key or token in any committed
  `appsettings*.json` (other than an obviously local dev value) is Critical; rotate it, do not just delete it.
- Data Protection keys: persist to a shared store (blob, Redis, DB) and protect them when running more than
  one instance, or cookies/antiforgery tokens break and are not encrypted at rest.

## Authorization inventory (do this in every audit)
The scanner cannot see missing authorization. Build this table by hand (or with grep) before anything else:
controller/endpoint group, route, auth attributes (`[Authorize]`, roles, policy, custom permission attribute),
where the tenant/company id comes from (route, query, header, token, none), and whether an access check runs
(service call or filter). Then follow every by-id action into its query and confirm a tenant predicate.
`[Authorize]` alone on a route that takes `companyId` from the caller is IDOR until proven otherwise. When one
controller in a family has the check and its siblings do not, the siblings are the bug. Fix it once in a filter
that runs whenever a `companyId` route/query value is present, then add one cross-tenant test per controller.

## The app as an OAuth client (Xero, QuickBooks, Google, Stripe Connect...)
- `state` is a server-issued, single-use random nonce stored with user + tenant + provider + expiry (or a
  Data Protection-protected payload with expiry). Never `"{userId}|{companyId}"`: the callback is anonymous,
  so identity read from an unsigned state is attacker-chosen, and any re-check "for that user" checks the
  attacker's pick. Take the user and tenant from the consumed nonce record, never from the state string.
- PKCE when the provider supports it. Exact redirect URIs registered.
- Encrypt stored third-party access and refresh tokens (`IDataProtector` via an EF value converter); they
  are long-lived keys to customer data. Protect the key ring.
- Refresh-token rotation: serialize refreshes per connection (row lock or `xmin` check) or two parallel
  refreshes invalidate each other.

## Inbound webhooks
- Verify the signature over the raw body with a constant-time compare; reject old timestamps (replay).
- Dedupe on the provider event id with a unique index; process idempotently.
- Return non-2xx when processing fails so the provider retries. Swallowing the exception and returning 200
  loses the event forever. Better: persist the event, return 200, process from a queue with retries.
- Events arrive out of order: compare the event's created time or object version before applying it, so a
  late `updated` cannot resurrect a `canceled`.
- Entitlement checks fail closed when the billing record is missing.

## Logging and privacy
- Never log request bodies wholesale, Authorization headers, tokens, passwords, card numbers, national ids.
- `Microsoft.Extensions.Compliance.Redaction` for classified data in logs.
- HTTP logging middleware: configure `RequestHeaders` allow-list; it is off by default for a reason.

## Supply chain
- `<NuGetAudit>true</NuGetAudit>` + `<NuGetAuditMode>all</NuGetAuditMode>` (transitive) +
  `<WarningsAsErrors>NU1901;NU1902;NU1903;NU1904</WarningsAsErrors>` (or severity threshold you agree on).
- Lock files (`RestorePackagesWithLockFile`) for reproducible builds in CI, `--locked-mode` on restore.
- Package source mapping in `nuget.config` when using private feeds (dependency confusion).
- Pin SDK with `global.json` (`rollForward: latestFeature`).
