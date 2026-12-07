Verdict: **5.5/10.** Broad and often useful, but the scanner is unsafe as a gate, several templates are not production-ready, and multiple absolute claims are technically false.

## Must fix

1. **`scripts/dotnet-audit.cs:148` leaks secrets into reports.**  
   SEC010 detects a hardcoded secret, then stores the original line in Markdown and JSON. The audit creates a second credential leak.  
   **Correction:** suppress snippets for secret rules or redact every finding centrally before storage, console output, Markdown, and JSON.

2. **`scripts/audit.ps1:4-15` and `audit.sh:4-15` always appear successful.**  
   PowerShell uses `Continue` and never checks `$LASTEXITCODE`; bash lacks `set -euo pipefail`. Build, test, restore, or audit failures do not fail CI.  
   **Correction:** capture each exit code and exit nonzero. Bash should use `set -euo pipefail`; PowerShell should use `$ErrorActionPreference='Stop'` plus explicit native-command checks.

3. **`scripts/dotnet-audit.cs:134-145`: `inAsync` never resets.**  
   After the first async method, every later line in the file is treated as inside async code, corrupting DAT009 results.  
   **Correction:** parse syntax with Roslyn. A line-state regex cannot reliably identify method boundaries.

4. **`scripts/dotnet-audit.cs:44-123`: regex scanning ignores syntax.**  
   It matches strings, block comments, generated constructs, separate policies, and formatting variants while missing multiline invocations, aliases, helper methods, and indirect configuration. SEC015 at lines 263-264 can combine `AllowAnyOrigin` and `AllowCredentials` from unrelated policies.  
   **Correction:** use Roslyn syntax and semantic analysis for C# rules; report configuration heuristics as low-confidence leads.

5. **`scripts/dotnet-audit.cs:212-223` has a false package compatibility model.**  
   “Package major must match TFM major” is not generally true for `Microsoft.Extensions.*`, EF providers, or libraries targeting an earlier compatible TFM. EF 10 can run in a `net11.0` application. Provider major must match EF Core, not necessarily the app TFM.  
   **Correction:** inspect each package’s resolved target assets and EF dependency range from `project.assets.json`; remove guessed parity logic.

6. **`security.md:61`: “must start with root” is vulnerable.**  
   `/srv/files-evil/x` starts with `/srv/files`. It also ignores separator, case, symlink, and reparse-point issues.  
   **Correction:** reject rooted input, resolve both paths, use `Path.GetRelativePath`, reject `..`/rooted results, and define a symlink policy.

7. **`Program.cs:140`: canceled requests are “handled” with no status.**  
   Returning `true` without completing or setting the response can record a misleading 200 response. The same bug appears in `api.md:59`.  
   **Correction:** if the response has not started, set the organization’s chosen client-cancel status, commonly 499 internally, then return true; otherwise avoid attempting a response.

8. **`Program.cs:23-25,48-55` duplicates options binding and mishandles key material.**  
   Validation applies to DI options, while JWT uses a separately bound object. `[MinLength(32)]` measures characters, not 256 bits of entropy.  
   **Correction:** configure JWT through validated `IOptions<JwtOptions>` or a post-configurer. Store a Base64 key, decode it, and validate at least 32 random bytes.

9. **`Directory.Packages.props:10-33` claims unproven exact versions.**  
   “Verified on NuGet” is unsupported, and future patch numbers such as `10.0.15`, `10.11.1`, and test package versions may not exist or may be incompatible.  
   **Correction:** generate the template from a tested lock file and publish the verification date, restore output, and package source. Never invent future versions.

10. **`Program.cs:65` omits the validation package from the package template.**  
    `AddValidation()` requires the applicable .NET validation package/reference; it is absent from `Directory.Packages.props` and the package comment.  
    **Correction:** include and reference `Microsoft.Extensions.Validation`, then compile the complete template in CI.

11. **`observability-resilience.md:22-35` does not export logs.**  
    `builder.Logging.AddOpenTelemetry(...)` adds the provider but no OTLP exporter. The trace and metric exporters do not export logs.  
    **Correction:** configure the logging provider with `AddOtlpExporter()` or explicitly document that logs go elsewhere.

12. **`performance.md:48-50`: “set No Reset On Close=true” is dangerous.**  
    It can leak session state between pooled users and is not a general PgBouncer requirement.  
    **Correction:** default to reset-on-close; enable this only after proving no session state is used and documenting the isolation risk.

13. **`ci.yml:38-41` ignores Moderate and Low advisories.**  
    This contradicts `NuGetAuditLevel=low`, and the props file does not promote NU1901-NU1904 to errors.  
    **Correction:** define an explicit severity policy, fail consistently, and use NuGet audit output or warnings-as-errors rather than locale-sensitive `grep`.

14. **`efcore.md:129-141` gives unsafe retry guidance.**  
    Reusing one context and clearing its tracker inside a replayable delegate is fragile, especially with uncertain commit outcomes.  
    **Correction:** create a fresh context per attempt and use the provider’s execution strategy transaction pattern, including commit verification where required.

## Should improve

1. Replace absolute rules such as “every async path,” “every string has a max length,” and “every list endpoint is paginated” with scoped rules and documented exceptions.
2. Licensing findings should identify license, version, organization/revenue conditions, and usage. “Requires a commercial license for most companies” is not adequate legal analysis.
3. `SKILL.md` duplicates too much reference material. Make it a shorter router; its “ANY .NET work” trigger wastes tokens on small library tasks.
4. The scanner’s score is meaningless: arbitrary weights, three-hit caps, no repository-size normalization, confidence, suppression mechanism, or verified/unverified distinction.
5. “Copy-ready” templates need a real sample solution compiled and integration-tested on Windows and Linux.

## Missing topics

- Database isolation levels, deadlock retries, connection exhaustion, partitioning, backups, restore drills, and disaster recovery.
- Serious multi-tenancy: tenant resolution, pooled-context state reset, row-level security, cache keys, background jobs, and cross-tenant tests.
- Data classification, retention/deletion, encryption, key rotation, tamper-resistant audit logs, and privacy obligations.
- Contract testing, OpenAPI breaking-change detection, message schema compatibility, and consumer-driven tests.
- Workload identity, OIDC/BFF browser security, CSRF details, DNS-rebinding-resistant SSRF defense, SBOMs, provenance, and signed artifacts.

## What is genuinely good

The vertical-slice guidance, real-database testing, fallback authorization, concurrency warnings, migration discipline, outbox coverage, ProblemDetails usage, and emphasis on verifying scanner hits are solid. The breadth is strong. The claimed reliability is not.