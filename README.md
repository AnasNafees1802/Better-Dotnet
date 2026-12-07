<div align="center">

# Better-Dotnet

**Your AI coding agent, writing .NET the way a senior engineer ships it to production.**

An agent skill for Claude Code, Codex, Cursor, Gemini CLI, Copilot, OpenCode, Windsurf and Antigravity.
Secure defaults, correct EF Core concurrency, real-database tests, clean builds, and a 61-rule Roslyn scanner for existing code.

[![License: MIT](https://img.shields.io/badge/License-MIT-green.svg)](LICENSE)
[![.NET 10](https://img.shields.io/badge/.NET-10%20LTS-512BD4)](https://dotnet.microsoft.com/)
[![Agent Skills](https://img.shields.io/badge/Agent%20Skills-compatible-0f6e64)](#supported-agents)
[![Codex review](https://img.shields.io/badge/Codex%20review-9.7%2F10-black)](benchmark/codex-review)

</div>

---

## Install

**macOS / Linux / WSL**
```bash
curl -fsSL https://raw.githubusercontent.com/AnasNafees1802/Better-Dotnet/main/install.sh | bash
```

**Windows (PowerShell)**
```powershell
irm https://raw.githubusercontent.com/AnasNafees1802/Better-Dotnet/main/install.ps1 | iex
```

The installer finds every AI agent on your machine and adds the skill to each one. Restart your agent and it is active.
Run the same command again to update.

<details>
<summary>Options: pick agents, install everywhere, uninstall, dry run</summary>

```bash
# macOS / Linux
curl -fsSL https://raw.githubusercontent.com/AnasNafees1802/Better-Dotnet/main/install.sh | bash -s -- --agents claude,codex
curl -fsSL https://raw.githubusercontent.com/AnasNafees1802/Better-Dotnet/main/install.sh | bash -s -- --all
curl -fsSL https://raw.githubusercontent.com/AnasNafees1802/Better-Dotnet/main/install.sh | bash -s -- --uninstall
curl -fsSL https://raw.githubusercontent.com/AnasNafees1802/Better-Dotnet/main/install.sh | bash -s -- --dry-run
```
```powershell
# Windows
$env:BETTER_DOTNET_AGENTS = "claude,codex"; irm https://raw.githubusercontent.com/AnasNafees1802/Better-Dotnet/main/install.ps1 | iex
$env:BETTER_DOTNET_UNINSTALL = "1";         irm https://raw.githubusercontent.com/AnasNafees1802/Better-Dotnet/main/install.ps1 | iex
# or with parameters:
& ([scriptblock]::Create((irm https://raw.githubusercontent.com/AnasNafees1802/Better-Dotnet/main/install.ps1))) -All
```
From a clone: `./install.sh` or `.\install.ps1`. Pin a version with `BETTER_DOTNET_REF=v1.5.0`.

The installer only touches `<agent>/skills/dotnet-production`. A folder with that name that it did not create is moved to a timestamped backup, never deleted.
</details>

### Supported agents

| Agent | Detected by | Installed to |
|---|---|---|
| Claude Code | `~/.claude` or `claude` on PATH (respects `CLAUDE_CONFIG_DIR`) | `~/.claude/skills/` |
| OpenAI Codex | `~/.codex` or `codex` (respects `CODEX_HOME`) | `~/.codex/skills/` |
| Gemini CLI | `~/.gemini` or `gemini` | `~/.gemini/skills/` |
| Google Antigravity | `~/.gemini/antigravity` or `antigravity` | `~/.gemini/antigravity/skills/` |
| Cursor | `~/.cursor` or `cursor` / `cursor-agent` | `~/.cursor/skills/` |
| GitHub Copilot CLI | `~/.copilot` or `copilot` | `~/.copilot/skills/` |
| OpenCode | `~/.config/opencode` or `opencode` | `~/.config/opencode/skills/` |
| Windsurf | `~/.codeium/windsurf` or `windsurf` | `~/.codeium/windsurf/skills/` |
| Any other Agent Skills client | always | `~/.agents/skills/` |

Using an agent that reads only a rules file? Add one line to it: `For any .NET work, read ~/.agents/skills/dotnet-production/SKILL.md first and follow it.`

---

## Use it

Just ask. The skill loads itself on .NET work.

```text
Build an orders API with EF Core and PostgreSQL, JWT auth, and no overselling under load.
Audit this repo for production readiness.
Upgrade this solution from .NET 8 to .NET 10.
Make this endpoint safe under concurrent requests.
```

Run the scanner on any repo (needs the .NET 10 SDK):
```bash
dotnet run ~/.claude/skills/dotnet-production/scripts/dotnet-audit.cs -- . --md audit.md --fail-on high
```

---

## What your agent gets

| Mode | What it does |
|---|---|
| **New project** | .NET 10 LTS solution with central package management, NuGet audit, warnings as errors, analyzers, fallback auth policy, rate limits, timeouts, ProblemDetails, OpenTelemetry, health checks, xUnit v3 on Microsoft.Testing.Platform with a real database, chiseled non-root Docker image and CI. |
| **Existing code** | Reads the repo's conventions first, then changes it without breaking them. |
| **Audit** | Scanner for leads, then a risk-ordered checklist: authorization inventory, IDOR, secrets, JWT, OAuth client flows, webhooks, EF Core concurrency, transactions, async misuse, compose exposure. Every finding with `file:line` and a fix. |
| **Upgrade** | .NET 6/7/8/9 to 10 with the breaking changes that bite, package majors matched to the TFM, and what to verify after. |

It covers APIs, workers, gRPC, SignalR, Blazor Server, Aspire, libraries and CLIs.

Inside [`skills/dotnet-production`](skills/dotnet-production):
- `SKILL.md` is the router: modes, quality gates, defaults, and support status (.NET 8 and 9 reached end of support on 10 Nov 2026).
- `references/` holds 14 deep guides that load only when needed: EF Core 10 + Npgsql, security, API, architecture, performance, observability, resilience, messaging, testing, C#, deployment, upgrade, enterprise (multi-tenancy, RLS, DR, audit trail), workloads, and the review checklist.
- `templates/` holds files that compile and pass tests: `Program.cs`, `Directory.Build.props`, `Directory.Packages.props`, `global.json`, `Dockerfile`, `ci.yml`, `.editorconfig`, test project.
- `scripts/dotnet-audit.cs` is a single-file Roslyn scanner: 61 rules, MSBuild import-chain evaluation, secret redaction, suppressions, Markdown/JSON output, and CI exit codes. Its self-test has 31 expectations and all pass.

---

## Results

Measured, not claimed. Everything here is reproducible from [`benchmark/`](benchmark).

### 1. Same spec, with and without the skill

One written spec ([`TASK_SPEC.md`](benchmark/TASK_SPEC.md)): an orders and inventory API on .NET 10, EF Core and PostgreSQL. One build without the skill, one with it. A separate C# harness ([`bench.cs`](benchmark/bench.cs)) ran 51 black-box probes and load tests against both.

| | Without skill | With skill |
|---|---:|---:|
| Black-box probes passed (auth, JWT tampering, `alg:none`, validation, ProblemDetails, concurrency, headers) | 49 / 51 | **51 / 51** |
| Production hardening controls present | 7 / 20 | **19 / 20** |
| Automated tests | 14 | **21** |
| Static scan score | 87 | **95** |
| Oversold stock under concurrent orders | 0 | 0 |

**Throughput:** 5 alternating runs per side, 64 clients, median requests/sec.

| Endpoint | Without | With |
|---|---:|---:|
| GET list page | 1,186 | 1,314 |
| GET search | 499 | 571 |
| GET by id | 2,766 | 3,209 |
| POST order | 742 | 663 |

Run-to-run noise on one laptop reached 2x, which is bigger than any gap above, so there is **no speed claim**. What the data shows: the extra security and hardening cost no measurable throughput.

### 2. Independent review by OpenAI Codex

Codex CLI was asked to review the skill honestly, not kindly. Each round's must-fix list was fixed and sent back with evidence.

| Round | 1 | 2 | 3 | 4 | 5 |
|---|---|---|---|---|---|
| Score | 5.5 | 8.2 | 8.7 | 9.1 | **9.7** |

> "Remaining real must-fix: none. ... Score: 9.7/10. Final ship decision: Yes."

Full reviews: [`benchmark/codex-review/`](benchmark/codex-review).

### 3. A real production codebase

The skill audited a private 104k-line fintech backend (.NET 8, EF Core, PostgreSQL) without modifying it. It found cross-tenant data access, an OAuth state flaw and startup code that hid customer data. No static rule flagged any of these; the skill's audit method did, by making the agent read the code that matters. Each critical finding was re-checked against the source.

That run also improved the skill. v1.5 added an authorization-inventory procedure, outbound OAuth and webhook rules, and recalibrated a scanner rule that was burying real issues under 57 false Highs.

---

## FAQ

**Does it lock me into a framework or paid packages?** No. It defaults to the platform (Minimal APIs, built-in validation, `IExceptionHandler`, `System.Text.Json`) and flags license traps: MediatR 13+, AutoMapper 15+, MassTransit 9+ and FluentAssertions 8+ are commercial or dual licensed.

**Is the scanner a replacement for review?** No. It finds patterns. The skill's job is to make the agent find the design flaws a pattern cannot see.

**Desktop or mobile?** Out of scope. This is for server-side .NET.

## Contributing

Issues and pull requests are welcome. For a scanner change, add a fixture and an expectation in `skills/dotnet-production/scripts/selftest/fixture/expected.txt`, then run `pwsh skills/dotnet-production/scripts/selftest.ps1`.

## Author

Built by **Anas Nafees**
- Website: [anasnafees.com](https://anasnafees.com)
- LinkedIn: [linkedin.com/in/anas-nafees](https://www.linkedin.com/in/anas-nafees)

If it saved you a production incident, a star helps others find it.

## License

[MIT](LICENSE)
