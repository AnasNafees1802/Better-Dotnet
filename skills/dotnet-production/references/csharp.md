# Modern C# (12/13/14) idioms and pitfalls

## Defaults for every project
- `<Nullable>enable</Nullable>` and treat nullable warnings as errors. `!` (null-forgiving) needs a reason.
- `<ImplicitUsings>enable</ImplicitUsings>`, file-scoped namespaces, `sealed` by default for classes not
  designed for inheritance (also a small perf win).
- `required` members for mandatory initialization; `init` for immutable DTOs; `record` for DTOs/values.
- Primary constructors for DI in services (`sealed class X(ILogger<X> log)`); the parameters are mutable
  captures, so do not reassign them; assign to a `readonly` field if you need immutability guarantees.
- Collection expressions (`[1, 2, 3]`, `[..a, ..b]`), pattern matching (`is { Length: > 0 }`, `switch` expressions).
- C# 14 (.NET 10): `field` keyword in properties, extension members (`extension(T t) { ... }`),
  null-conditional assignment (`a?.B = c`), `nameof` on unbound generics. Use when they clarify.

## Async rules
- Async all the way; name methods `...Async`; accept `CancellationToken ct = default` as the last parameter in
  libraries, required in internal app code.
- `async void` only for event handlers. `async` lambdas passed to `Action` (e.g. `List.ForEach`) are async void.
- Inside `try`/`using` you MUST `return await` (eliding it disposes the resource or exits the try before the
  task finishes). Elsewhere eliding `await` is a micro-optimization not worth the lost stack frames.
- `Task.WhenAll` for independent I/O (not over one DbContext). `Parallel.ForEachAsync` with
  `MaxDegreeOfParallelism` for bounded fan-out.
- Timeouts: `CancellationTokenSource.CreateLinkedTokenSource(ct)` + `CancelAfter`, or `WaitAsync(timeout, ct)`.
- `lock` cannot contain `await`; use `SemaphoreSlim(1,1)` with `WaitAsync`/`Release` in `try/finally`.
  .NET 9+ has `System.Threading.Lock` for sync locks.

## Exceptions
- Catch specific exceptions; `catch (Exception)` only at boundaries (middleware, background loop) and log it.
- Never swallow (`catch { }`). Never `throw ex;` (resets the stack), use `throw;`.
- Guard clauses: `ArgumentNullException.ThrowIfNull(x)`, `ArgumentOutOfRangeException.ThrowIfNegative(n)`,
  `ArgumentException.ThrowIfNullOrWhiteSpace(s)`.

## Disposal
- `using var` / `await using var` for `IDisposable`/`IAsyncDisposable`. Do not dispose DI-owned services.
- Streams from `HttpResponseMessage`: dispose the response.

## Strings, culture, comparisons
- `StringComparison.Ordinal`/`OrdinalIgnoreCase` for identifiers, keys, protocol text. Culture-aware only for UI.
- `string.Equals(a, b, StringComparison.OrdinalIgnoreCase)` instead of `a.ToLower() == b.ToLower()`.
- Parsing/formatting machine data: `CultureInfo.InvariantCulture`.
- `StringBuilder` or `string.Join`/`string.Create` in loops.

## Money and time
- `decimal` for money; round with `MidpointRounding.ToEven` or as the business specifies; store currency.
- `DateTimeOffset` + `TimeProvider`; `DateOnly`/`TimeOnly` for dates without time.

## Collections
- Return `IReadOnlyList<T>`/`IReadOnlyCollection<T>` from APIs; accept the narrowest interface needed.
- Avoid multiple enumeration of `IEnumerable<T>` (materialize once).
- `Dictionary.TryGetValue` over `ContainsKey` + indexer. `CollectionsMarshal` only in measured hot paths.

## Equality and hashing
- Records give value equality; be careful with mutable collections inside records (reference equality).
- Override `GetHashCode` with `HashCode.Combine` whenever you override `Equals`.

## Analyzers that pay for themselves
Built-in .NET analyzers with `<AnalysisLevel>latest-recommended</AnalysisLevel>`; plus optionally
`Meziantou.Analyzer`, `Roslynator.Analyzers`, `SonarAnalyzer.CSharp`. Notable rules: CA2007 (libraries
only), CA1848 (use LoggerMessage), CA2016 (forward CancellationToken), CA1062, CA2000, CA5394 (insecure
random for security), CA3001+ (injection), VSTHRD (if using Microsoft.VisualStudio.Threading).
Security randomness: `RandomNumberGenerator`, never `Random`.
