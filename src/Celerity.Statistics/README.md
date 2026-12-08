# Celerity.Statistics

Streaming summary statistics in bounded memory. Part of the
[Celerity](https://github.com/marius-bughiu/Celerity) family of high-performance
.NET libraries.

The BCL summarizes a sequence with `Average`, `Sum`, `Min` and `Max`, and stops
there. There is no quantile type, no sampler, no variance, no higher moment and
no accumulator that can be fed one value at a time — so summarizing a stream
means keeping the stream, which is the one thing a stream will not let you do.

## What's in the box

- **`DDSketch`** — quantiles with a *relative* error guarantee: the reported
  value is within `α` of the true one at **every** quantile, in memory
  proportional to the log of the value range rather than to the sample count.
  1% of 10 ms and 1% of 10 s, which is what latency work wants. Handles
  negatives and zero, merges bucket-exactly across shards unless an operand
  has already collapsed, and says out loud
  (`HasCollapsed`) when a bin budget has run out and the guarantee has stopped
  holding for the quantiles that resolve to a collapsed bucket.
- **`ReservoirSampler<T>`** — a fixed-size uniform sample of a stream of unknown
  length, via Li's **Algorithm L**: `O(k)` memory and `O(k · log(n / k))` random
  draws over the whole stream, not one per item. Seeded, so the sample is
  reproducible on a given runtime and platform — but not promised byte-identical
  across them, because the skip arithmetic runs through `Math.Log` / `Math.Exp`,
  whose last bit .NET does not fix across runtimes.
- **`WeightedReservoirSampler<T>`** — a fixed-size **weighted** sample, without
  replacement, of a stream of unknown length and total weight: each item is
  offered with a weight, and the sample is distributed like `k` successive
  draws in proportion to weight. Efraimidis–Spirakis **A-ExpJ**, so once the
  reservoir is full a skipped item costs one subtraction, not a random draw and
  a logarithm. Shards **merge exactly**.
- **`RunningStatistics`** — count, mean, variance, standard deviation, skewness,
  kurtosis, min and max in a **single pass**, using Welford's recurrence
  extended to the fourth moment. A mutable struct, so `default` is a valid empty
  accumulator and an array of per-bucket statistics costs no allocations.
  Mergeable by Chan's parallel formulas.
- **`RunningCovariance`** — the same idea for **two** streams: both means and
  variances, covariance, Pearson correlation and the least-squares slope,
  intercept and R² of `y` on `x`, in a single pass with no allocation. Stable
  where the four-running-sums shortcut reports a wrong-signed slope. The span
  overload computes 256-pair blocks with a SIMD two-pass and was measured 6.0–6.6×
  faster than the LINQ two-pass locally; one pair at a time it is about even
  with a list append. Mergeable.
- **`RollingQuantile<T>`** — the **exact** quantile (a rolling median, p99, …)
  of the last `w` values of a stream, `O(log w)` per value and `O(1)` to read.
  Two heaps meet at the quantile, and a slot index replaces the expiring value
  in place, so nothing is searched for.
- **`AliasTable`** — **weighted random sampling** from fixed weights: an `O(n)`
  build, then `O(1)` per draw with one 64-bit random value, one multiply and one
  load, using Vose's alias method. Exact integer build, so zero weights are never
  drawn. Immutable, so threads can share it, each with its own generator.
- **`DynamicWeightedSampler`** — weighted random sampling when the weights
  **change between draws**: `O(log n)` to reassign a weight and `O(log n)` a
  draw, via a sum tree. Every update recomputes its path from the children, so
  the total never drifts and a zero weight is never drawn. `Select(position)`
  serves stratified batches such as prioritized experience replay.
- **`KllSketch<T>`** — quantiles with a *rank* error guarantee, for **any**
  `IComparable<T>`: strings, timestamps, `decimal`. The KLL sketch keeps about
  `3K` values plus 8 per level (614 at the default `K = 200` after a
  million values), answers `GetRank` ("what fraction
  was at or below *x*?") as well as quantiles, and merges across shards.

## Where it wins, and where it does not

- **`DDSketch` is not exact.** It trades a bounded relative error for bounded
  memory. If every sample fits comfortably in a `List<double>` and you query
  once, sort it — the sketch wins on memory and on repeated queries, not on a
  single exact answer.
- **`DDSketch`'s guarantee is relative, not absolute.** Near zero, a relative
  error is a very small absolute one, and far from zero it is a large one. That
  is the right shape for latencies and sizes, and the wrong shape for a value
  that can be any magnitude with equal significance.
- **`ReservoirSampler` has no `Merge`.** A uniform merge of two reservoirs needs
  a hypergeometric draw over the two stream lengths; replaying one side's
  retained items into the other over-weights the shorter stream. Rather than
  ship a subtly biased merge, it ships without one. `WeightedReservoirSampler`
  does merge, exactly, because its keys are drawn per item.
- **`RunningStatistics` wins on accuracy, not on speed.** It is measurably
  *slower* than the two-pass LINQ shape — CI puts it at 1.9× — because it
  maintains all four moments on every `Add`. What it buys is a single pass over
  a stream it never retains, and an answer the `sum` / `sumOfSquares` shortcut
  gets wrong: that one is cheaper still and can return a negative variance.
- **`RunningCovariance` one pair at a time is about even with a list append**:
  1.22× slower at a thousand pairs, 1.16× faster at a hundred thousand (local
  run). Its per-pair win is flat memory. Hand it spans when the data is in
  memory, which measured 6.0–6.6× faster than the LINQ two-pass.
- **`RollingQuantile` holds its window**, `w` values plus `2w` ints, and answers
  one quantile per instance. Against a sorted array plus a queue it is 2.5×
  faster at a 1,000-value window and 32× at 100,000.
- **`AliasTable`'s build loses** to the prefix-sum pass it replaces: 8.6×
  at 100 outcomes, 8.7× at 10,000 and 12× at a million. It pays off after
  about `n / 10` draws, since the draws themselves are 3.9×, 7.9× and 11.5×
  faster than prefix sums plus `Array.BinarySearch`. The weights are fixed.
- **`DynamicWeightedSampler` draws barely faster than prefix sums** when
  nothing changes (1.10–1.29×): both are `log₂ n` dependent loads, and
  `AliasTable` is the pick for fixed weights. The win is when
  weights move: with an update before every draw it measured 11.5× faster than
  the better `O(n)` hand-roll at 10,000 outcomes and 718× at a million, but
  1.27× **slower** than a linear walk at 100 outcomes.
- **`KllSketch` loses on short streams and on `Add`.** At 100,000 values a
  ingest-then-query is 2.2× faster than a sorted `List<T>`, and a p99 after
  every new value 5.5× faster than keeping the list sorted by insertion; at a
  thousand values it loses both, and `Add` is always 8–13× slower than an
  append. Its bound is probabilistic, about 1%
  of the stream at the default `K = 200`.
- **`ReservoirSampler` loses on short streams**, where Algorithm L's
  transcendentals dominate: 6.2× slower than materializing at a thousand items,
  1.7× faster at a hundred thousand. The crossover is around ten thousand.

- **`WeightedReservoirSampler` loses on short streams** too. With a 100-item
  sample it measured 1.3–1.4× slower than the `PriorityQueue` A-Res hand-roll
  at a thousand items, and 4.1× (per item) to 5.5× (span) faster at a hundred
  thousand. The crossover is around 30 to 50 times the capacity.

## Quick start

```csharp
using Celerity.Statistics;

// Quantiles over an unbounded stream, 1% relative accuracy.
var latencies = new DDSketch(relativeAccuracy: 0.01);
foreach (double ms in requestLatencies)
{
    latencies.Add(ms);
}

Console.WriteLine($"p50 {latencies.GetQuantile(0.5):F2} ms");
Console.WriteLine($"p99 {latencies.GetQuantile(0.99):F2} ms");

// Merge per-shard sketches into a global one.
foreach (DDSketch shard in shards)
{
    latencies.Merge(shard);
}

// A 1,000-item uniform sample of a stream of unknown length.
var sample = new ReservoirSampler<string>(capacity: 1_000, seed: 42);
foreach (string line in logLines)
{
    sample.Add(line);
}

// 100 requests, each kept in proportion to how long it took.
var slowest = new WeightedReservoirSampler<string>(capacity: 100, seed: 42);
foreach ((string path, double ms) in requests)
{
    slowest.Add(path, ms);
}

// Single-pass moments, no allocation.
var stats = new RunningStatistics();
stats.Add(payloadSizes);
Console.WriteLine($"{stats.Mean:F1} ± {stats.StandardDeviation:F1} bytes");

// How latency tracks payload size: correlation and a least-squares line.
var fit = new RunningCovariance(payloadSizes, latenciesMs);
Console.WriteLine($"r = {fit.Correlation:F2}; {fit.Slope:F4} ms per byte");

// The exact median of the last 1,001 samples, updated per sample.
var median = new RollingQuantile<double>(windowSize: 1_001, quantile: 0.5);
foreach (double ms in requestLatencies)
{
    median.Add(ms);
}

Console.WriteLine($"rolling median {median.Value:F2} ms");

// O(1) weighted draws: a 70 / 20 / 10 split across three backends.
var split = new AliasTable([70d, 20d, 10d]);
var rng = new Celerity.Primitives.Pcg32(seed: 42);
int backend = split.Sample(ref rng);

// O(log n) draws from weights that move: reweight a backend as its latency changes.
var routes = new DynamicWeightedSampler([1d / 12, 1d / 15, 1d / 40]);
routes[2] = 1d / 9;
int next = routes.Sample(ref rng);

// Percentiles of any comparable type, with a rank-error bound.
var versions = new KllSketch<Version>();
foreach (Version v in clientVersions)
{
    versions.Add(v);
}

Console.WriteLine($"median client {versions.GetQuantile(0.5)}");
```

## Documentation

- [API reference](https://github.com/marius-bughiu/Celerity/blob/main/docs/api/statistics.md)
- [Benchmark dashboard](https://marius-bughiu.github.io/Celerity/dev/bench/)
- [Main README](https://github.com/marius-bughiu/Celerity/blob/main/README.md)

## License

MIT
