# Performance

## Order of operations
1. Fix the known pitfalls (below). They are not micro-optimizations; they are bugs at scale.
2. Measure with production-like data and load: `bombardier`/`k6`/`NBomber` for HTTP, BenchmarkDotNet for code.
3. Profile the real bottleneck: `dotnet-counters monitor -p <pid>` (GC, threadpool queue, exceptions/sec),
   `dotnet-trace collect`, `dotnet-gcdump`, EF/DB query logs, `EXPLAIN ANALYZE`.
4. Optimize the top item, re-measure, keep the benchmark.

Most API latency is the database. Check queries and indexes before touching C#.

## Pitfalls that kill throughput
| Pitfall | Symptom | Fix |
|---|---|---|
| Sync over async (`.Result`, `.Wait()`) | Thread pool starvation, latency cliffs under load | async all the way |
| `new HttpClient()` per call | Socket exhaustion, DNS staleness | `IHttpClientFactory` |
| Unbounded queries / no paging | Memory spikes, timeouts | `Take`, max page size, streaming |
| N+1 queries | Linear DB round trips | projection / `Include` / batch |
| Tracking on reads | 2-3x CPU + memory on reads | `AsNoTracking()` |
| Huge `Include` graphs | Cartesian explosion | `Select`, `AsSplitQuery` |
| Missing indexes | Seq scans | index filter/join/order columns; check plans |
| Exceptions as control flow | CPU, noisy telemetry | return results |
| `$"..."` in log calls | Allocations even when level is off | message templates / `[LoggerMessage]` |
| `Task.Run` in request handlers | Steals pool threads, no gain | remove; await I/O directly |
| Locking with `lock` around I/O | Serialized requests | `SemaphoreSlim` async or redesign |
| Large object allocations per request (>85KB) | LOH churn, Gen2 GCs | `ArrayPool<T>`, streaming, `RecyclableMemoryStream` |
| Reading entire request/response body into strings | Memory | stream with `System.Text.Json` async APIs |
| `ToList()` then `Count()`/`Any()` | Pulls rows | `CountAsync`/`AnyAsync` in SQL |

## Built-in wins
- `AddDbContextPool` (and `AddPooledDbContextFactory`) for EF context reuse.
- Output caching / `HybridCache` for hot reads; response compression only for large, non-secret payloads
  (BREACH risk when compressing responses that echo secrets over TLS) and usually at the proxy instead.
- `[LoggerMessage]` source-generated logging for hot paths.
- System.Text.Json source generation (`JsonSerializerContext`) for AOT and lower startup/allocations.
- `FrozenDictionary`/`FrozenSet` for read-mostly lookup tables built at startup.
- `SearchValues<T>` for repeated character/string searches; `Span<T>`/`stackalloc` for parsing.
- `<InvariantGlobalization>true</InvariantGlobalization>` when you do not need culture data (smaller, faster);
  do not set it if you format dates/currency per culture.
- Server GC is the default for ASP.NET Core. For many small containers consider `DOTNET_GCDynamicAdaptationMode=1`
  (DATAS, default on in .NET 9+) which already adapts heap count to load.
- Native AOT (`<PublishAot>true</PublishAot>` + `WebApplication.CreateSlimBuilder`) for small, fast-starting
  services and functions. EF Core AOT support is still limited (precompiled queries experimental); typical EF
  APIs stay JIT. Do not force AOT on a large existing app.
- ReadyToRun (`<PublishReadyToRun>true</PublishReadyToRun>`) improves startup without AOT restrictions.

## Database throughput
- Connection pool: Npgsql default `Maximum Pool Size=100` per connection string per process. Replicas x pool
  must stay below Postgres `max_connections`; use PgBouncer (transaction mode) at scale. In transaction mode
  avoid session state (SET, advisory locks, LISTEN, temp tables); prepared statements need PgBouncer 1.21+.
  Leave Npgsql reset-on-close at its default; `No Reset On Close=true` is an optimization only after you have
  proven no session state is used, because state then leaks between pooled callers.
- Npgsql `Multiplexing=true` can raise throughput for many small queries (not with transactions-heavy loads).
- Batch inserts: `AddRange` + one `SaveChangesAsync` (EF batches), or binary `COPY` (`NpgsqlBinaryImporter`)
  / `SqlBulkCopy` for 10k+ rows.
- Read replicas for heavy reporting: separate read-only DbContext with its own connection string.

## Async correctness that affects performance
- `ValueTask` only when the result is often synchronous and the API is hot; never await a ValueTask twice.
- `IAsyncEnumerable<T>` to stream results to the response (ASP.NET Core streams JSON arrays).
- `Channel<T>` for producer/consumer inside a process; bounded with `FullMode` set (backpressure).
- `ConfigureAwait(false)`: needed in libraries, not needed in ASP.NET Core app code (no sync context).

## Benchmarking checklist (BenchmarkDotNet)
```csharp
[MemoryDiagnoser]
public class SkuParsing
{
    [Benchmark(Baseline = true)] public bool Old() => ...;
    [Benchmark] public bool New() => ...;
}
// dotnet run -c Release -- --filter *SkuParsing*
```
Release build, no debugger, report mean + allocations, compare against baseline, commit the benchmark.

## HTTP load testing quick recipe
- Warm up first (JIT, pools, caches), then measure 30-60s runs at fixed concurrency.
- Report RPS, p50/p95/p99 latency, error rate, and CPU. Compare like with like (same machine, same data).
- Tools: `bombardier -c 64 -d 30s URL`, k6 scripts, NBomber (C#), or a small `HttpClient` + `Stopwatch` harness.
