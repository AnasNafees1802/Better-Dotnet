# dotnet-production

An agent skill that makes AI coding agents build and audit server-side .NET the way a principal engineer
would: secure defaults, correct EF Core concurrency, real-database tests, clean builds, and a Roslyn-based
scanner for existing repositories.

Targets .NET 10 (LTS) with guidance for upgrading from 6/8/9. Verified on 2026-12-07 against .NET SDK 10.0.302,
EF Core 10, Npgsql 10 and PostgreSQL 15.

## What is inside

| Path | Purpose |
|---|---|
| `SKILL.md` | Entry point: mode selection (new project, change, audit, upgrade), workflows, quality gates, rules |
| `references/` | Loaded on demand: architecture, EF Core, API, security, performance, observability, background work, testing, C#, deployment, upgrade, enterprise, workloads, review checklist |
| `templates/` | Compiled and tested: `Directory.Build.props`, `Directory.Packages.props`, `global.json`, `.editorconfig`, `Program.cs`, `Tests.csproj`, `Dockerfile`, `.dockerignore`, `ci.yml` |
| `scripts/dotnet-audit.cs` | Static scanner (61 rules, Roslyn syntax aware, secret redaction, suppressions) |
| `scripts/audit.ps1`, `audit.sh` | Full audit: scan, build, tests, vulnerable/deprecated/outdated packages; non-zero exit on failure |
| `scripts/selftest.ps1`, `selftest.sh` | Regression tests for the scanner (31 expectations) |

## Install

One line, every detected agent. See the [repository README](../../README.md#install).

## Use

Ask for the work in plain words; the skill triggers on .NET topics. Examples:
- "Build an orders API with EF Core and Postgres."
- "Audit this repo for production readiness."
- "Upgrade this solution from .NET 8 to .NET 10."

Run the scanner directly (needs the .NET 10 SDK; first run downloads Roslyn from NuGet):
```
dotnet run scripts/dotnet-audit.cs -- <repo> --md audit.md --json audit.json --fail-on high
```
Mark a reviewed false positive with `// audit-ignore RULEID reason` on the line or the comment line above,
or list `RULEID path/prefix` in `.dotnet-audit-ignore` at the repo root.

## Evidence

See the [repository README](../../README.md#results) and [`benchmark/`](../../benchmark): an A/B test (same task, with and without
the skill), five rounds of independent review by OpenAI Codex, and a read-only audit of a 104k-line production codebase.

## Limits

- The scanner reads syntax, not compiled semantics: it does not follow helper methods or aliases. Treat it as
  a lead generator and verify each finding; the review checklist covers what it cannot see.
- Package versions in `templates/Directory.Packages.props` are pinned as of the verification date. Refresh them.
- Desktop and mobile UI frameworks are out of scope.
