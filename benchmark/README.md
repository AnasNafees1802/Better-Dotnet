# Benchmark

| Path | What it is |
|---|---|
| `TASK_SPEC.md` | The spec both builds were given |
| `apps/baseline` | Build without the skill |
| `apps/withskill` | Build with the skill (v1.0 at the time) |
| `bench.cs` | Probe + load harness: 51 black-box probes, then load per endpoint |
| `run-pair.ps1` | Runs both apps one after the other against local PostgreSQL |
| `results/` | Raw JSON: `r1..r5` are the alternating throughput runs, `w1..w3` an extra set run with `-LogLevel Warning` |
| `codex-review/` | The five rounds of review by OpenAI Codex |

Reproduce (needs the .NET 10 SDK, PostgreSQL on localhost:5432 and `psql` on PATH):

```powershell
foreach ($i in 1..5) { pwsh benchmark/run-pair.ps1 -Tag "r$i" -PgPassword <your-postgres-password> }
```

Compare medians, not single runs. On a laptop, run-to-run noise can reach 2x.
