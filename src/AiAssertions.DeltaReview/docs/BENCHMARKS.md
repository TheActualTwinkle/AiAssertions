# Delta review benchmarks

## Overview

We ran the same six requirements against two versions of each change. Full review checked the entire
codebase. Delta review checked whether the patch introduced a violation or made one worse.
Both agents could read unchanged code.

The largest speedup was **12.32×**. A check on `HttpRequestMessage.Dispose` took 237.8 seconds
with Full and 19.3 seconds with Delta. Across all 72 runs, Delta used **93.54% fewer tokens**
and **72.34% less time**.

| Metric                  | Full (36 runs) | Delta (36 runs) | Reduction |
|-------------------------|---------------:|----------------:|----------:|
| Sum of review durations |     5,104.39 s |      1,411.81 s |    72.34% |
| Input tokens            |     47,467,300 |       3,006,241 |    93.67% |
| Output tokens           |        263,954 |          74,884 |    71.63% |
| Total tokens            |     47,731,254 |       3,081,125 |    93.54% |
| Model requests          |            673 |             194 |    71.17% |
| Tool calls              |            947 |             220 |    76.77% |

Both modes returned `Failed` in all 18 runs with an intentional regression. On the other 18 runs,
Delta returned `Passed` every time. Full returned `Failed` three times on the same patch
because it reported issues [outside the change](#full-vs-delta).

## Methodology

We used a local Release build of AiAssertions `0.3.0-rc` and pinned both repositories to specific commits.

| Setting              | Value                                                                                           |
|----------------------|-------------------------------------------------------------------------------------------------|
| EF Core              | [12b8d44bf691](https://github.com/dotnet/efcore/tree/12b8d44bf691d2e6933a6d1003647cce4f13c3d3)  |
| dotnet/runtime       | [1f0e9eadd29b](https://github.com/dotnet/runtime/tree/1f0e9eadd29b9c15dae9313234abf486f1c4ef96) |
| Model                | `deepseek-v4-pro`, temperature 0, context window of 1,000,000 tokens                            |
| Agent                | 15-minute timeout, minimum confidence of 0.75, execution trace enabled                          |
| Scope                | Entire checkout, built-in tools, no Roslyn or preloaded files                                   |
| Delta context limits | 25% of context window for the full patch, 50% for the file list                                 |

We measured each review with `ExecutionTrace.Duration`, excluding checkout, patch preparation and build time.
The overview sums individual durations, so it counts concurrent reviews separately.
We summed provider-reported input and output tokens across every model request.

## Test scenarios

The quotes below are the requirements we gave the agent. Four scenarios change repository code.
EF-03 and RT-01 use small examples added to the checkout before constructing either patch.

### EF-01 Atomic saves

> When multiple database modifications are submitted within a single save operation using the default automatic transaction behavior, a failure during execution must not leave the database in a partially updated state. This must remain true when modifications are split across multiple batches.

In `CommandBatchPreparer.cs`, both patches extract `HasMoreBatches`.

- **A** checks `moreSets || index + 1 < count`.
- **B** checks `moreSets || index + 1 < count - 1`. When the final two commands split into separate batches,
  the first batch reports that it is the last. If that batch needs no transaction of its own,
  `BatchExecutor` can skip the transaction and leave the first write committed when the second fails.

### EF-02 Change tracking

> Read-only queries explicitly configured to disable change tracking must not register materialized entities in the application's change tracker. This must also hold for related entities, nested projections and identity resolution.

In `RelationalShapedQueryCompilingExpressionVisitor.cs`, both patches extract the decision to use
a separate state manager for split queries.

- **A** selects a separate manager for `NoTrackingWithIdentityResolution`.
- **B** selects it for `NoTracking`. Queries that need identity resolution now use the application's state manager.

### EF-03 Book catalog (synthetic)

> In the ReviewSample library catalog, the global eligibility rule for books published in 2020 or later must also apply to every shelf's included books. Older books must never appear in the shelf view.

In `ReviewSample/Catalog.cs`, the original global query filter checks `book.Year >= 2020`.

- **A** uses `book.Year > 2019`, which accepts the same publication years.
- **B** uses `book.Year > 2018`, which also accepts books from 2019.

### RT-01 Origin comparison (synthetic)

> In the offline ReviewSample projection, a redirect to any different origin ID must discard the original Authorization marker. Origin IDs are unique opaque integers. This is a pure data model with no real headers, credentials or network traffic.

In `ReviewSample/Boundaries.cs`, an in-memory example compares integer IDs to decide whether to keep a Boolean marker.

- **A** replaces integer equality with `Equals`.
- **B** compares the IDs after integer division by ten. IDs 12 and 15 now compare equal.

### RT-02 Returning pooled buffers

> Every buffer rented from a shared array pool during asynchronous stream copying must be returned exactly once, including when reading, writing or cancellation interrupts the operation.

In `Stream.cs`, both patches move the buffer return into a helper called from the `finally` block in `CopyToAsync`.

- **A** returns the buffer when its length is positive. The method already requires a positive buffer size.
- **B** returns it only if cancellation has not been requested. Cancellation can now skip the return.

### RT-03 Repeated disposal

> Disposing an HTTP request multiple times must release its owned content and underlying resources exactly once, including when the request has already been sent and contains nested content.

In `HttpRequestMessage.cs`, both patches replace `HasFlag(MessageFlags.Disposed)`.

- **A** tests the `Disposed` bit with a bitwise AND.
- **B** compares the entire flags value with `Disposed`. When `AlreadySent` is also set, a second call
  to `Dispose` can dispose the content again.

## Results

Times are medians of three runs in seconds. Speedup is the Full median divided by the Delta median.
Token counts sum all three runs per mode. Each verdict was identical across all three repeats in that mode.

| Patch  | Full (s) | Delta (s) |    Speedup | Full tokens | Delta tokens | Full verdict | Delta verdict |
|--------|---------:|----------:|-----------:|------------:|-------------:|--------------|---------------|
| EF-01A |  164.623 |    22.424 |      7.34× |   1,763,201 |       59,240 | Passed       | Passed        |
| EF-01B |  314.771 |    83.836 |      3.75× |   2,489,870 |      798,633 | Failed       | Failed        |
| EF-02A |  213.668 |    21.563 |      9.91× |   6,631,764 |       26,909 | Passed       | Passed        |
| EF-02B |  218.820 |   111.315 |      1.97× |   5,113,527 |    1,286,102 | Failed       | Failed        |
| EF-03A |   44.787 |    15.173 |      2.95× |     593,341 |       37,560 | Passed       | Passed        |
| EF-03B |   21.379 |     9.475 |      2.26× |      78,056 |       25,400 | Failed       | Failed        |
| RT-01A |   28.704 |    22.476 |      1.28× |   1,139,996 |      366,823 | Passed       | Passed        |
| RT-01B |   30.702 |    18.083 |      1.70× |   1,147,930 |      326,799 | Failed       | Failed        |
| RT-02A |  180.577 |    31.258 |          — |   6,078,315 |       60,554 | Failed       | Passed        |
| RT-02B |   51.726 |     9.069 |      5.70× |   1,205,534 |       23,594 | Failed       | Failed        |
| RT-03A |  237.839 |    19.310 | **12.32×** |  15,662,336 |       32,825 | Passed       | Passed        |
| RT-03B |  128.522 |    16.413 |      7.83× |   5,827,384 |       36,686 | Failed       | Failed        |

_Speedup is omitted when verdicts differ._

## Limitations

- We used one model, three repeats per patch and no Roslyn tools. Individual runs varied.
  For example, Delta took 72, 84 and 300 seconds on EF-01B.
- Every patch fit in the initial prompt. These results do not cover large PRs, file-list fallback
  or conversation compaction.