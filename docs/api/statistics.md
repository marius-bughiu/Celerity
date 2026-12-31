# Statistics API reference

`Celerity.Statistics` ships **streaming summary statistics in bounded memory** — quantiles,
sampling and moments over a stream you cannot hold. The BCL summarizes a sequence with `Average`,
`Sum`, `Min` and `Max` and stops there: there is no quantile type, no sampler, no variance, no
higher moment, and no accumulator that can be fed one value at a time. So summarizing a stream
means keeping the stream, which is the one thing a stream will not let you do.

```bash
dotnet add package Celerity.Statistics
```

```csharp
using Celerity.Statistics;
```

> **Note:** On .NET 8/9, install version 3.6.x instead — see [migration](../migration.md#upgrading-from-36x-to-37x).

The package depends only on `Celerity.Primitives` (for the seedable struct PRNGs); it does not pull
in the collections.

## Contents

- [Choosing a summary](#choosing-a-summary)
- [DDSketch](#ddsketch)
- [ReservoirSampler](#reservoirsampler)
- [WeightedReservoirSampler](#weightedreservoirsampler)
- [RunningStatistics](#runningstatistics)
- [RunningCovariance](#runningcovariance)
- [RollingQuantile](#rollingquantile)
- [AliasTable](#aliastable)
- [DynamicWeightedSampler](#dynamicweightedsampler)
- [KllSketch](#kllsketch)
- [Where these lose](#where-these-lose)

## Choosing a summary

| Your workload | Use | Why |
|---|---|---|
| p50 / p90 / p99 latency over a stream that never ends | `DDSketch` | A relative error bound at every quantile, in memory proportional to the log of the value range rather than to the sample count. |
| Percentiles per shard, combined into a global one | `DDSketch.Merge` | Two sketches of the same accuracy merge without re-reading either input — bucket-exactly, unless an operand has already collapsed. |
| An exact median of data you already hold and will not add to | `Array.Sort` + index | Nothing beats a pre-sorted array indexed in `O(1)`. The sketch is for the case where you cannot keep the data or it keeps changing. |
| Percentiles of strings, timestamps, `decimal` or any other comparable type, over a stream | `KllSketch<T>` | A **rank**-error bound (about ±1% of the stream at the default `K = 200`) for any `IComparable<T>`, in about `3K` retained values (plus 8 per level; 614 at `K = 200` after a million). `DDSketch` takes only `double`. |
| "What fraction of the stream is at or below *x*?" — a CDF, an SLO attainment, a rank of a value | `KllSketch<T>.GetRank` | The rank question answered directly, with the same rank-error bound. |
| Values near zero, mixed signs, or a few distinct values with heavy ties | `KllSketch<T>` | A relative error says little near zero, and discrete data puts thousands of ranks on one value; a rank bound holds for both. |
| A rolling median or p99 over the last *w* values — a median filter, a "spike over the recent median" alarm | `RollingQuantile<T>` | Exact, `O(log w)` per value and `O(1)` to read. It holds the window, which is what makes it exact; `DDSketch` cannot forget old values. |
| A bounded sample of a stream of unknown length — log lines, trace spans, request bodies | `ReservoirSampler<T>` | `O(k)` memory and `O(k · log(n / k))` random draws, uniform to the precision of the generator, and it never needs to know `n`. |
| A bounded **weighted** sample of a stream — requests by latency, log lines by bytes, accounts by spend | `WeightedReservoirSampler<T>` | Successive weighted sampling without replacement, `O(k)` memory, one subtraction per skipped item, and an exact `Merge` across shards. `ReservoirSampler` is uniform only and `AliasTable` needs every weight up front. |
| Draw outcomes at random in proportion to fixed weights — a traffic split, a loot table, a Monte-Carlo step, negative sampling | `AliasTable` | `O(1)` a draw after an `O(n)` build, where the prefix-sum search everyone writes is `O(log n)` dependent loads a draw. The BCL's `Random.GetItems` is uniform only. |
| Draw in proportion to weights that **change between draws** — live load balancing, prioritized experience replay, lottery scheduling, stochastic simulation | `DynamicWeightedSampler` | `O(log n)` to reassign a weight and `O(log n)` a draw, where both hand-rolls are `O(n)` per step and rebuilding an `AliasTable` is `O(n)` per change. |
| Mean and standard deviation of a stream, or of one bucket among many | `RunningStatistics` | One pass, no allocation, numerically stable, and a `struct` so per-bucket accumulators live inline. |
| Skewness / kurtosis | `RunningStatistics` | Welford extended to the fourth moment (Terriberry). There is no BCL equivalent at all. |
| How two streams move together — correlation, covariance, a trend line of one against the other | `RunningCovariance` | Covariance, Pearson r and the least-squares slope / intercept / R² in one pass with no allocation. The span overload measured 6.0–6.6× faster than the LINQ two-pass locally. Merges across shards. |
| Mean of a sequence you can enumerate twice and that fits in memory | `Enumerable.Average` | If the two-pass shape is available and the magnitudes are ordinary, LINQ is fine. |

## DDSketch

A mergeable quantile sketch with a **relative**-error guarantee.

```csharp
var latencies = new DDSketch(relativeAccuracy: 0.01);

foreach (double ms in requestLatencies)
{
    latencies.Add(ms);
}

Console.WriteLine($"p50 {latencies.GetQuantile(0.5):F2} ms");
Console.WriteLine($"p99 {latencies.GetQuantile(0.99):F2} ms");
```

### How it works

Each value is mapped to bucket `ceil(log_γ(v))` of a geometric ladder with `γ = (1 + α) / (1 − α)`,
and the sketch counts how many values landed in each bucket. Because the ladder is geometric rather
than uniform, every reported quantile is within a **relative** `α` of the true value:

```
|reported − actual| ≤ α · |actual|
```

That is the guarantee latency work wants — 1% of 10 ms and 1% of 10 s, not a fixed number of
milliseconds that is meaningless at one end of the range and useless at the other. It holds for any
quantile of any distribution, and unlike a t-digest it holds at the median as strongly as at the
tail. At the default 1% accuracy a bucket spans 2%, so covering nanoseconds to hours takes about
1,500 buckets — inside the default 2,048 budget.

### Constructors

| Constructor | Notes |
|---|---|
| `DDSketch()` | 1% relative accuracy, 2048 bins per ladder. |
| `DDSketch(double relativeAccuracy)` | Accuracy in `[1e-6, 1)`; the default bin budget. |
| `DDSketch(double relativeAccuracy, int maxBins)` | `maxBins` in `[1, 2^26]`. |

Below `1e-6` the bucket index of an extreme `double` no longer fits in an `int`, so the constructor
rejects it rather than overflowing silently.

### Adding

| Member | Notes |
|---|---|
| `Add(double value)` | Finite values only; **zero and negatives are accepted**. |
| `Add(double value, long count)` | The same, with a multiplicity. `count` must be positive, and must not push `Count` past `long.MaxValue`. |
| `Add(ReadOnlySpan<double> values)` | Every value in the span. |

Negatives go into a mirrored second ladder and zero into its own counter, because `log` has nothing
to say about either. The only values rejected are `NaN` and the infinities, with an
`ArgumentOutOfRangeException` — which every `Add` form also throws when the addition would overflow
`Count`. The span form has already added the values before the one that throws.

### Querying

| Member | Returns |
|---|---|
| `GetQuantile(double quantile)` | The bucketed value at that quantile, or `NaN` if the sketch is empty. |
| `GetQuantiles(ReadOnlySpan<double> quantiles, Span<double> destination)` | Several at once, into a caller-owned span. Allocates nothing. The destination must not overlap the quantile list — it is written while the list is still being read — though disjoint slices of one array are fine. |
| `Count` / `Sum` / `Average` / `Min` / `Max` | Tracked directly rather than read off the buckets, so none of them is subject to `α`. `Count`, `Min` and `Max` are exact; `Sum` is accumulated with Neumaier compensation, which makes it correct to the last bit or two rather than exact, and is `±∞` once the *running* total leaves the range — which can happen before the final sum would have, since compensation cannot recover an already-infinite total. `Average` derives from `Sum`. |
| `BinCount` | Live buckets across both ladders — the memory footprint, in buckets. |
| `HasCollapsed` | Whether the bin budget has bound. See below. |
| `RelativeAccuracy` / `MaxBins` | What the sketch was built with. |

`GetQuantile(0)` and `GetQuantile(1)` return the **bucketed** extremes. Use `Min` / `Max` when the
exact ones are wanted.

### The bin budget, and when the guarantee stops holding

A stream spanning an unexpectedly wide range would allocate a bucket per decade forever, so a bin
budget bounds each ladder. When it is exhausted the **lowest** buckets collapse together — the low
end of *that ladder*, which is where a geometric ladder packs its buckets most densely and so loses
the least by folding them — and `HasCollapsed` turns `true`, at which point the `α` guarantee no
longer holds for any quantile resolving to a collapsed bucket. The collapse is reported rather than
hidden, because a guarantee that has quietly stopped holding is worse than none.

That is **not** necessarily a low quantile of the stream. The positive and negative ladders are
budgeted independently, so if most of the stream is negative, a collapsed bucket in the positive
ladder sits at a high global rank — p99 can land in it. `HasCollapsed` tells you the sketch has lost
resolution somewhere; it does not tell you which quantiles are affected, so treat it as a signal to
widen the budget rather than as a bound on where to trust the answer.

The range a budget covers is proportional to `maxBins × α`, so it shrinks as the accuracy tightens:
2048 bins span about 17 decades at the default 1% accuracy and under two at 0.1%. If you tighten
`relativeAccuracy`, raise `maxBins` with it, and check `HasCollapsed` rather than assuming:

```csharp
var precise = new DDSketch(relativeAccuracy: 0.001, maxBins: 16_384);
// ... add values ...

if (precise.HasCollapsed)
{
    // Some buckets were folded together; quantiles resolving to them are no longer
    // accurate to 0.1%. Widen the budget.
}
```

### Merging

```csharp
var global = new DDSketch(0.01);

foreach (DDSketch shard in perShardSketches)
{
    global.Merge(shard);
}
```

`Merge` requires the same `RelativeAccuracy` on both sides — the ladders must line up — and throws
`ArgumentException` otherwise, or when the combined `Count` would overflow. The operand is left
unchanged, and merging an empty sketch is a no-op.

Bucket counts add, so the result is identical to a sketch that consumed both streams —
**as long as neither operand has collapsed**. A collapsed operand arrives carrying only the buckets
that survived, and no merge can unfold them however wide the target's budget is; `HasCollapsed`
travels with the counts so the result says so. The two may differ in `MaxBins` and the result keeps
the target's budget, but a shard fleet that wants replay-equivalent merges should give every shard
the same budget as well as the same accuracy.

## ReservoirSampler

A fixed-size uniform sample of a stream whose length is not known in advance.

```csharp
var sample = new ReservoirSampler<string>(capacity: 1_000, seed: 42);

foreach (string line in logLines)
{
    sample.Add(line);
}

foreach (string retained in sample.Sample)
{
    Console.WriteLine(retained);
}
```

After any number of items, each of the `n` seen has probability `k / n` of being one of the `k`
retained. The sampler never needs to know `n` in advance and never stores more than `k` items.

### Algorithm L, not Algorithm R

The textbook reservoir sampler (Algorithm R) draws one random number per item. This is Li's
**Algorithm L**, which draws a geometric *skip* and jumps over the items that cannot win, so it
makes `O(k · log(n / k))` draws over the whole stream instead of `n`. As algorithms both are exactly
uniform — the difference is only the cost.

**Uniform to the precision of the generator, not beyond it.** The retention probabilities are exact
in real arithmetic, but the skip is drawn by comparing logarithms of draws taken from a 2^52-point
grid, so each decision lands within about `2^-53` of its true probability. On a two-item stream at
capacity 1, for instance, the second item is retained exactly when `U₁ + U₂ > 1`; the tie at `1` has
nonzero mass on a discrete grid, so the realized probability differs from `½` by about `2^-53`.
Which way that tie falls is decided by the last bit of the library logarithms and is not fixed
across runtimes — the same reason this type promises no cross-platform reproducibility. Algorithm R
would have none of this, its decision being an exact integer comparison, but it costs a draw per
item, which is the entire reason this type is Algorithm L. The deviation sits around fourteen orders
of magnitude below the sampling noise a k-item sample already carries. The skip counter is maintained inside `Add`, so the sampler is still
fed one item at a time and the caller does not have to be able to seek forward in its source.

### Surface

| Member | Notes |
|---|---|
| `ReservoirSampler<T>(int capacity, ulong seed)` | The convenience form, on a seeded `Pcg32`. |
| `ReservoirSampler<T, TRng>(int capacity, TRng rng)` | Any `struct` `IRandomSource` — `Xoshiro256StarStar`, `WyRand`, … |
| `Add(T item)` | Returns whether the item was retained. |
| `Add(ReadOnlySpan<T> items)` | Every item in the span, in order. |
| `Sample` | A `ReadOnlySpan<T>` over the sampler's own storage — no copy, no allocation. Prefer it to enumerating, which allocates an iterator. |
| `Count` / `Capacity` / `TotalSeen` / `IsFull` | Retained, budget, stream length, and whether the reservoir filled. |
| `this[int index]`, `GetEnumerator()` | The type implements `IReadOnlyList<T>`. |
| `Clear()` | Discards the sample and the stream position, leaving the generator where it is. |

The retained items are in arbitrary order, not stream order. The `Sample` span is invalidated by any
subsequent `Add` or `Clear`, and so is an enumerator — which enforces it: its next `MoveNext` throws
`InvalidOperationException`, as every mutable Celerity collection's does. That includes an `Add` that
discards its item, so whether a loop that adds while it reads fails does not depend on the draw.

Sampling is seeded: the same seed and the same stream produce the same sample on the same runtime
and platform. It is deliberately **not** promised byte-identical *across* platforms the way
`Celerity.Ring` is — the skip arithmetic goes through `Math.Log` and `Math.Exp`, whose last bit .NET
does not contractually fix across runtime versions or architectures, and one ulp either side of a
`Math.Floor` boundary changes the next replacement index and every draw after it. The PRNG is
exactly portable; the transcendentals on top of it are not.

A random source of your own may throw, though the library's never do. The exception reaches the caller, and
the sampler stays as it was: the item it threw on counts as not offered. Offer that item again once the
source works. The sampler draws only for items that are about to enter, so skipping one biases the sample.
A source that changes the sampler it is drawing for gets an `InvalidOperationException`.

There is no `IEnumerable<T>` overload of `Add`, because an overload set holding both a span and a
sequence makes an array argument ambiguous under C# 12. A sequence is a one-line `foreach`.

### Why there is no `Merge`

Combining two reservoirs into one that is still uniform over the union requires drawing how many of
the `k` output slots come from each side from a hypergeometric distribution over the two stream
lengths. Replaying one side's retained items into the other over-weights the shorter stream. Rather
than ship a subtly biased merge, the sampler ships without one: sample the shards separately, or
feed one sampler.

## WeightedReservoirSampler

A fixed-size **weighted** sample, without replacement, of a stream whose length and total weight
are not known in advance. It does for weights what `ReservoirSampler` does for a uniform sample, and
unlike `AliasTable` it needs no weight before it starts.

```csharp
// Keep 100 requests, each in proportion to how long it took.
var slowest = new WeightedReservoirSampler<Request>(capacity: 100, seed: 42);

foreach (Request request in requests)
{
    slowest.Add(request, request.Elapsed.TotalMilliseconds);
}

foreach (Request kept in slowest.Sample)
{
    Console.WriteLine(kept.Path);
}
```

The retained sample has the distribution of `k` successive draws **without replacement**, each draw
picking a remaining item with probability proportional to its weight. An item twice as heavy is twice
as likely to be the first one chosen. Only the ratios between weights matter, so they need not sum to
anything.

### A-ExpJ, not A-Res

The textbook weighted reservoir is Efraimidis and Spirakis' **A-Res**: give every item the key
`U^(1/w)` and keep the `k` largest. It is exact, but every item pays a random draw and a logarithm.
This type is the same paper's **A-ExpJ**, the exponential-jumps form, which is to A-Res what Algorithm L
is to Algorithm R. Once the reservoir is full it draws how much *weight* must pass before the next item
can enter. Every item in between costs one subtraction and one comparison. The sample has exactly
A-Res's distribution.

How much that saves depends on how many items enter, and that depends on the weights. With
comparable weights it is about `k · ln(n / k)`: some 700 entries in a stream of a hundred thousand
at `k = 100`. Skewed weights can move the count either way, and a stream whose weights keep
growing, each item outweighing everything before it, enters nearly every item. Then the sampler
costs about what the hand-roll does. The test suite
checks this against exact successive-sampling probabilities, for one sampler and for a merge of two.

The keys are held as `ln(−ln U) − ln w`, the logarithm of A-Res's exponential form. `U^(1/w)` rounds
to exactly 1 at a weight of `1e300`, and `−ln(U) / w` overflows at `1e-310`. The logarithm is finite
for every positive finite weight, subnormals included, and it orders items the same way.

The jump itself is a weight, and at the far ends of the double range it would leave the range too:
a threshold built from weights near `1e308` puts it past `double.MaxValue`, and one built from
subnormal weights makes it a subnormal with only a few bits of precision. While the threshold is in
that zone, which takes weights beyond about `1e±290`, the sampler draws a key per item instead, which
is A-Res itself. The result is still exact, at the hand-roll's cost per item. The switch depends only
on the threshold, not on a draw, so it does not bias the sample.

### Surface

| Member | Notes |
|---|---|
| `WeightedReservoirSampler<T>(int capacity, ulong seed)` | The convenience form, on a seeded `Pcg32`. |
| `WeightedReservoirSampler<T, TRng>(int capacity, TRng rng)` | Any `struct` `IRandomSource`, such as `Xoshiro256StarStar` or `WyRand`. |
| `Add(T item, double weight)` | Returns whether the item was retained. A weight of `0` is counted and never retained. A negative, `NaN` or infinite weight throws `ArgumentOutOfRangeException` and changes nothing. `TotalSeen` is checked: past `long.MaxValue`, which only repeated merges can reach, `Add` and `Merge` throw `OverflowException` and change nothing. |
| `Add(ReadOnlySpan<T> items, ReadOnlySpan<double> weights)` | One weight per item, in order. Every weight is validated before the first item is offered, so a bad one leaves the sampler untouched. Past the fill it runs the countdown in locals, which makes it the faster way in. A span over the sampler's own storage, such as its `Sample`, is copied first, and that copy is the only allocation an `Add` makes. |
| `Merge(WeightedReservoirSampler<T, TRng> other)` | Folds another sampler of the same capacity in, exactly. See below. |
| `Sample` | A `ReadOnlySpan<T>` over the sampler's own storage, with no copy and no allocation. |
| `Count` / `Capacity` / `TotalSeen` / `TotalWeight` / `IsFull` | Retained, budget, stream length (zero weights included), the running weight sum, and whether the reservoir filled. |
| `this[int index]`, `GetEnumerator()` | The type implements `IReadOnlyList<T>`. |
| `Clear()` | Discards the sample, the stream position and the weight total, leaving the generator where it is. |

The retained items are in arbitrary order: not stream order and not weight order. The `Sample` span
and any enumerator are invalidated by a later `Add`, `Merge` or `Clear`. The enumerator enforces
this, including after an `Add` that discards its item, as `ReservoirSampler`'s does.

`TotalWeight` is a `double` running sum: exact for integer weights below `2^53`, rounded like any
floating-point sum otherwise, and `+∞` once the sum overflows. Sampling does not depend on it.

Seeding gives the same guarantee as `ReservoirSampler`: the same seed and the same stream of items
and weights produce the same sample on the same runtime and platform, but not byte-identically
across platforms, because the keys and jumps go through `Math.Log` and `Math.Exp`. A random source that
throws is handled as there, too: the item it threw on counts as not offered and should be offered again,
and a `Merge` it interrupts changes nothing.

### Merging

Unlike the uniform sampler, this one merges, and the merge is exact. A-Res keys are drawn
independently per item, so the `k` smallest keys of two reservoirs together are the `k` smallest of
the two streams together. `Merge` keeps those and adds the counters, then draws the next jump afresh
from the merged threshold. The exponential jump is memoryless, so redrawing it at any point is
allowed.

```csharp
var left = new WeightedReservoirSampler<string>(capacity: 50, seed: 1);
var right = new WeightedReservoirSampler<string>(capacity: 50, seed: 2);

// ...feed each shard on its own thread...

left.Merge(right); // a weighted sample of both shards' streams together
```

Two requirements: the samplers must have the same capacity, and they must be seeded differently.
Two samplers seeded alike draw the same keys in the same order, so their merge is correlated rather
than random.

## RunningStatistics

Single-pass, allocation-free moments.

```csharp
var stats = new RunningStatistics();

foreach (double value in stream)
{
    stats.Add(value);
}

Console.WriteLine($"{stats.Count} samples, mean {stats.Mean:F2} ± {stats.StandardDeviation:F2}");
Console.WriteLine($"range {stats.Min:F2} … {stats.Max:F2}, skew {stats.Skewness:F3}");
```

### Why not `sum` and `sumOfSquares`

A LINQ variance is a **two-pass** shape — average the sequence, then average the squared deviations
— which needs the sequence to be re-enumerable and so cannot summarize a stream. The one-pass
alternative everyone writes instead, accumulating `sum` and `sumOfSquares` and subtracting, is
numerically catastrophic when the mean is large relative to the spread: the two terms of
`sumOfSquares / n - mean²` agree in their leading digits and cancel, so the answer is built entirely
out of the digits that rounding already destroyed. It can and does return a negative variance.

At `1e10 ± 6` the shortcut misses a true variance of 30 by hundreds. Welford's recurrence — extended
here to the fourth moment (Terriberry) — updates the mean and the central moments directly and never
forms a large intermediate to subtract away.

### Surface

| Member | Notes |
|---|---|
| `Count` / `Sum` / `Mean` / `Min` / `Max` | `Sum` is `Mean × Count`. |
| `Variance` / `StandardDeviation` | The unbiased `n − 1` estimators. |
| `PopulationVariance` / `PopulationStandardDeviation` | The `n` denominator forms. |
| `Skewness` / `Kurtosis` | The biased `g₁` / `g₂` estimators; kurtosis is **excess** (a normal scores 0). |
| `Add(double)` / `Add(ReadOnlySpan<double>)` | One value, or a span in order. |
| `Merge(in RunningStatistics)` / `Combine(in, in)` | Chan's parallel formulas. |
| `Clear()` | Back to the empty state. |

Undefined statistics return `NaN` rather than throwing: `Mean` / `Min` / `Max` /
`PopulationVariance` / `PopulationStandardDeviation` on an empty accumulator, `Variance` /
`StandardDeviation` below two values, `Skewness` below three, `Kurtosis` below four, and both shape
statistics when the stream has zero variance.

**The domain is the finite doubles.** `Add` rejects `NaN` and the infinities with an
`ArgumentOutOfRangeException`, as `DDSketch.Add` does. A recurrence over deltas has no good answer
for them: `NaN` poisons the moments while leaving the extrema untouched, because a comparison
against `NaN` is false either way; and `∞ − ∞` is `NaN`, so a second infinity destroys the mean a
first one survived, and merging an infinite accumulator gives a different answer depending on which
side it is on. Rejecting at the boundary turns a silently poisoned statistic into a stack trace at
the value that caused it.

`Add` also throws `InvalidOperationException` once the accumulator holds `long.MaxValue` values, and
`Merge` throws `ArgumentException` when the combined count would overflow — reachable in sixty-odd
calls, because merging an accumulator into itself doubles its count.

### It is a mutable struct, deliberately

That makes `default` a valid empty accumulator, lets an array of per-bucket statistics live inline
with zero allocation, and keeps the add path free of an indirection:

```csharp
var perEndpoint = new RunningStatistics[endpointCount];
perEndpoint[endpoint].Add(latency);   // an array element is already a ref
```

The usual caveat applies: a copy is an independent snapshot, so `list[i].Add(x)` updates a temporary
and is lost. For a dictionary value, accumulate through
`CollectionsMarshal.GetValueRefOrAddDefault`:

```csharp
ref RunningStatistics slot = ref CollectionsMarshal.GetValueRefOrAddDefault(byEndpoint, endpoint, out _);
slot.Add(latency);
```

## RunningCovariance

Single-pass, allocation-free statistics of **two** streams — how they move together.
`RunningStatistics` summarizes one variable; this relates two: both means and variances, the
covariance, the Pearson correlation, and the ordinary-least-squares line of `y` on `x`.

```csharp
var fit = new RunningCovariance();

foreach (Request request in stream)
{
    fit.Add(request.PayloadKilobytes, request.LatencyMilliseconds);
}

Console.WriteLine($"r = {fit.Correlation:F3}, R² = {fit.RSquared:F3}");
Console.WriteLine($"latency ≈ {fit.Slope:F2} ms/KB × size + {fit.Intercept:F1} ms");
```

Data already in memory goes through the span overload, which is the fast path:

```csharp
var fit = new RunningCovariance(xs, ys);   // or fit.Add(xs, ys)
```

### Why not four running sums

The BCL has nothing that relates two variables. The LINQ answer — `Average` both sequences, then
`Zip` and sum the cross deviations — is a two-pass shape that needs both sequences in memory and pays
a delegate call per pair. The one-pass shortcut, accumulating `Σx`, `Σy`, `Σxy` and `Σx²` and
forming `(nΣxy − ΣxΣy) / (nΣx² − (Σx)²)`, cancels catastrophically for the reason given under
[RunningStatistics](#why-not-sum-and-sumofsquares). With x near `1e8` and a spread of a few units,
it reports a positive slope for data whose true slope is close to −1. The test suite pins that case.

### How it works

`Add(x, y)` runs the bivariate form of Welford's recurrence, which updates both means and the three
central co-moments directly. The reciprocal of the count is computed off the dependency chain, so
each mean's loop-carried work is a subtract and a multiply-add rather than a division.

`Add(xs, ys)` does not run the recurrence. It cuts the spans into 256-pair blocks and computes
each block's means and co-moments with a **corrected two-pass** over data that is still in L1, using
`Vector<double>`. It then folds each block in with the same update `Merge` uses. Two consequences:

- It agrees with per-pair adds up to floating-point rounding, not bit for bit, and its last bits can
  differ between machines with different vector widths.
- A block whose sum is not finite falls back to per-pair adds. That happens when the block holds a
  `NaN` or an infinity, or finite values large enough to overflow a sum. So validation stops at the
  first bad pair, with the pairs before it accumulated, just as it does for per-pair adds. A block
  also falls back when its squared deviations leave the `double` range: a spread near `1e154`
  overflows them and one near `1e-162` underflows them. Per-pair adds hold out a little longer, but
  past that the variances overflow or underflow there too.
- Each block mean is a single `double`. When the spread is down at the resolution of the values
  themselves (`1e16` and `1e16 + 2`, whose mean is not representable), that rounding drops variance
  *between* blocks that per-pair adds keep. Subtract a reference value — any one sample — from each
  coordinate first; covariance, correlation and slope do not change under a shift.

Each block mean is clamped into the block's range. A mean always lies there, and the clamp keeps a
repeated value exact: `0.1 × 3 / 3` is not `0.1` in binary floating point, so without the clamp a
constant coordinate would show a tiny spurious variance and a meaningless slope instead of `NaN`.

### Surface

| Member | Notes |
|---|---|
| `Count` / `MeanX` / `MeanY` | |
| `VarianceX` / `VarianceY` / `StandardDeviationX` / `StandardDeviationY` | The unbiased `n − 1` estimators. |
| `PopulationVarianceX` / `PopulationVarianceY` | The `n` denominator forms. |
| `Covariance` / `PopulationCovariance` | `n − 1` and `n` denominators. |
| `Correlation` | Pearson r, clamped to `[−1, 1]`. |
| `Slope` / `Intercept` / `RSquared` | The least-squares line of `y` on `x`. `RSquared` is `Correlation²`. |
| `Add(double, double)` / `Add(ReadOnlySpan<double>, ReadOnlySpan<double>)` | One pair, or the pairs `(x[i], y[i])` in order. The spans must be the same length. |
| `Merge(in RunningCovariance)` / `Combine(in, in)` | Chan's pairwise update for the co-moment as well as the variances. |
| `Clear()` | Back to the empty state. |

Undefined statistics return `NaN` rather than throwing: the means, population variances and
`PopulationCovariance` on an empty accumulator; the sample variances, deviations and `Covariance`
below two pairs; `Slope` and `Intercept` when every `x` is identical (a vertical line has no slope);
and `Correlation` and `RSquared` when either coordinate has zero variance. A constant `y` with
varying `x` therefore has a slope of `0` and an `RSquared` of `NaN`. The line fits exactly, but
there is no variance for it to explain.

The domain, the count limits and the mutable-struct semantics are the same as `RunningStatistics`.
`Add` rejects a `NaN` or infinite coordinate with an `ArgumentOutOfRangeException` naming `x` or `y`.
The span overload also throws `ArgumentException` for spans of different lengths, and does so before
accumulating anything. An array of per-bucket fits lives inline, and a dictionary value accumulates
through `CollectionsMarshal.GetValueRefOrAddDefault`.

### Against the BCL

A local run (Apple M4, .NET 10, BDN default job) against the LINQ two-pass slope — `Average`,
`Average`, `Zip(...).Sum()`, `Sum(...)`:

| Pairs | `Fit` (span overload) | `Accumulate` (one `Add` per pair, vs a `List<(double, double)>` append) |
|---|---|---|
| 1,000 | **6.0× faster**, 0 B vs 256 B | **1.22× slower**, 0 B vs 32 KB |
| 100,000 | **6.6× faster**, 0 B vs 256 B | **1.16× faster**, 0 B vs 4.0 MB |

## RollingQuantile

The exact quantile of the most recent `w` values of a stream — a rolling median, p95 or any other
fraction — updated in `O(log w)` per value and read in `O(1)`.

```csharp
// The median of the last 1,001 latency samples, updated as each one arrives.
var median = new RollingQuantile<double>(windowSize: 1_001, quantile: 0.5);

foreach (double latency in samples)
{
    median.Add(latency);
    if (median.IsFull && latency > 3 * median.Value)
    {
        Console.WriteLine($"spike: {latency}");
    }
}
```

Each `Add` appends to a fixed-size sliding window, evicting the oldest value once the window is
full. `Value` is the window's element of zero-based rank `⌊q · (n − 1)⌋` in sorted order, where `q`
is the quantile and `n` the window's count. NumPy calls this the `"lower"` method. The product is
taken in `double`, as NumPy takes it, so a quantile with no exact binary form can land one rank
below the exact-arithmetic answer: `0.29 · 100` is `28.999…`, so rank 28, not 29. A median over an
even window is therefore the lower of the two middle values, `q = 0` is the window minimum, and
`q = 1` the maximum. The answer is always a value from the window, never an interpolation or an
estimate.

### How it works

The window lives in two heaps that meet at the quantile: a max-heap of the values at or below it,
whose root is the answer, and a min-heap of the values above. A side table records, for every
window slot, where that slot's value currently sits in its heap. When the window is full, the new
value takes the expiring value's slot and its heap position, so nothing is searched for. If the new
value belongs on the other side, it trades places with that side's root instead. Either way an
`Add` costs at most two heap sifts and the heaps keep their sizes. Both heaps share one array of
`w` entries, each a value and the slot it arrived in, beside the `w`-entry position table. The footprint is
`w` values plus `2w` integers (plus any padding `T` needs), whatever the quantile. For `T = int` that is
12 bytes a value.

The BCL has no windowed quantile. The careful hand-roll keeps the window sorted in an array beside
a `Queue<T>` of arrival order, binary-searches the expiring and the new value, and shifts the
values between them by one place. That is a memmove, linear in the window, so it is quick for a
small window and slow for a large one. The more obvious `List<T>.RemoveAt` + `Insert` moves the
tail twice, and re-sorting per read is worse again. Against that careful hand-roll, sliding a full
window and reading the median after every sample measured **2.5× faster at 1,000 values, 5.0× at
10,000 and 32× at 100,000** on a local run (Apple M-series, .NET 10). Neither side allocates. The
CI-tracked numbers are on the [dashboard](https://marius-bughiu.github.io/Celerity/dev/bench/).

### Surface

| Member | Notes |
|---|---|
| `RollingQuantile<T>(int windowSize, double quantile)` | `windowSize ≥ 1`; `quantile` in `[0, 1]`. `NaN` is rejected. `T : IComparable<T>`. |
| `Add(T value)` / `Add(ReadOnlySpan<T> values)` | One value, or a span in order. Evicts the oldest value once the window is full. If a `CompareTo` throws, the value being added is left out and the window stays as it was before that value; the values before it in a span stay added. If a `CompareTo` changes the window, `Add` throws `InvalidOperationException`: the window keeps that change, and the value is left out. |
| `Value` / `TryGetValue(out T)` | The current quantile. `Value` throws `InvalidOperationException` on an empty window. |
| `Count` / `WindowSize` / `IsFull` / `Quantile` | Values in the window, its capacity, whether it has filled, and the fraction. |
| `Clear()` | Empties the window in `O(Count)`, releasing any references it held. |

While the window is still filling, `Value` is taken over the values seen so far. Check `IsFull`
when a partial window should not be read as a full one. Values are ordered by
`Comparer<T>.Default`, which puts a `null` reference first and, for `double`, `NaN` below every
number. One instance answers one quantile; for a median *and* a p99 over the same window, use two.

There is no enumerator. The window is a position in the caller's stream, and a caller who needs
its contents already has them.

## AliasTable

Weighted random sampling from a fixed discrete distribution. You build it once from `n` non-negative
weights in `O(n)`. Each draw after that returns index `i` with probability `weights[i] / Σ weights` in
`O(1)`: one 64-bit random value, one multiply and one table load, whatever the size of `n`.

```csharp
using Celerity.Primitives;
using Celerity.Statistics;

// A 70 / 20 / 10 traffic split across three backends.
string[] backends = ["blue", "green", "canary"];
var split = new AliasTable([70d, 20d, 10d]);

var rng = new Pcg32(seed: 42);
string target = backends[split.Sample(ref rng)];

// Or fill a buffer: one draw per element, and no allocation.
Span<int> batch = stackalloc int[256];
split.Sample(ref rng, batch);
```

Only the ratios between weights matter, so the weights do not have to sum to 1. Zero weights are
allowed and are never drawn. A weight that is negative, `NaN` or infinite is rejected, and so is a span
that is empty or all zeros. Weights near `double.MaxValue`, whose sum would overflow, are fine. The
generator is any struct `IRandomSource` from `Celerity.Primitives`, passed by `ref` and advanced in
place. The table is immutable, so threads can share it, as long as each one brings its own generator.

### How it works

This is Vose's version of Walker's **alias method**. The `n` outcomes are dealt into `n` buckets of
equal probability. Each bucket holds one outcome's own share and names a single *alias* that owns the
rest of that bucket. Pairing each under-full outcome with an over-full one fills every bucket exactly,
in one pass. A draw takes the high word of `random × n` as the bucket. The low word is the position
within the bucket, so a single 64-bit value picks both the bucket and the side of its threshold, with
no rejection loop. Each entry packs a 32-bit threshold and a 32-bit alias into 8 bytes, so a draw
touches one cache line.

The build works in exact integer arithmetic. Each outcome's share is rounded down to a multiple of
`2^-32 / n`, and the largest weight absorbs the remainder, so the probabilities sum to exactly 1 and
every outcome is within about `2^-32` of its exact probability. One visible consequence: a positive
weight whose share is below `2^-32 / n` rounds to zero and is never drawn. Mapping 2^64 random values
onto `n` buckets adds a bias below `n / 2^64`.

The BCL has no weighted sampler. The idiom is a `double[]` of prefix sums and an
`Array.BinarySearch` per draw. That is `O(log n)` probes, each depending on the last, so once the array
leaves cache, every probe is a miss. Against that idiom on the same `Pcg32` stream, a local run
(Apple M-series, the `net8.0` benchmark build rolled forward onto .NET 10) measured draws **3.9× faster at 100 outcomes, 7.9× at 10,000 and 11.5× at
1,000,000**: 8, 8 and 11 ns a draw, against 31, 65 and 122. The build is slower than the prefix-sum
pass (8.6× at 100 outcomes, 8.7× at 10,000 and 12× at 1,000,000). It pays for itself after roughly
`n / 10` draws: 18 at 100 outcomes, about 800 at 10,000 and about 84,000 at a million.
Neither side allocates per draw. The CI-tracked numbers are on the
[dashboard](https://marius-bughiu.github.io/Celerity/dev/bench/).

### Surface

| Member | Notes |
|---|---|
| `AliasTable(ReadOnlySpan<double> weights)` | `O(n)`. Throws `ArgumentException` (`ParamName` `"weights"`) on an empty span, a negative / `NaN` / infinite weight, or all zeros. The span is not retained. |
| `Sample<TRng>(ref TRng rng)` | One draw, `O(1)`, using exactly one `NextUInt64()`. `TRng : struct, IRandomSource`. |
| `Sample<TRng>(ref TRng rng, Span<int> destination)` | Fills the span with independent draws, one `NextUInt64()` per element. An empty span leaves the generator untouched. |
| `Count` | The number of outcomes. |

Draws are reproducible: the same table, generator and seed give the same sequence. The draw uses only
integer arithmetic, so unlike `ReservoirSampler` the sequence does not depend on the runtime's last-bit
behaviour for `Math.Log`. The weights are fixed at construction. A distribution that changes between
draws needs an `O(log n)` structure, and rebuilding this table costs `O(n)`: use
[`DynamicWeightedSampler`](#dynamicweightedsampler).

## DynamicWeightedSampler

Weighted random sampling when the weights **change between draws**. It holds `n` non-negative weights.
Reassigning any one of them costs `O(log n)`, and a draw returns index `i` with probability
`weights[i] / Σ weights` in `O(log n)`, one 64-bit random value per draw.

```csharp
using Celerity.Primitives;
using Celerity.Statistics;

// Route requests across backends in inverse proportion to their recent latency.
string[] backends = ["blue", "green", "canary"];
var routes = new DynamicWeightedSampler([1d / 12, 1d / 15, 1d / 40]);

var rng = new Pcg32(seed: 42);
string target = backends[routes.Sample(ref rng)];

// A latency sample came back: reweight that backend in O(log n).
routes[2] = 1d / 9;

// Take a backend out of rotation without renumbering the others.
routes[1] = 0d;
```

`Select(position)` is the same descent with the position supplied rather than drawn: it returns the
outcome whose slice of `[0, TotalWeight)` contains the position, with the slices laid end to end in
index order. The slices end at the tree's rounded partial sums, so a position within an ulp or two of
a boundary can map to the neighbouring outcome, and a weight too small to change the sum it is added
to can have no position at all. Prioritized experience replay uses it for **stratified** batches:
split the total into `k` equal segments and select one uniform position in each. Scale the fraction
`(j + u) / k` by the total rather than multiplying `j + u` by `total / k`: when `total / k` falls
below the smallest normal double, it rounds onto the subnormal grid and shortchanges the outcomes at
the top of the distribution. Otherwise the two differ only by rounding, and not at all when `k` is a
power of two, as below. (A subnormal total puts every position on that grid; `Sample` draws from
such a tree exactly.) Then clamp each position below `TotalWeight`: the product can round up to the
total itself for the last segment.

```csharp
// A stratified batch of k = 32 transitions, sampled by priority.
var priorities = new DynamicWeightedSampler(capacity);
// ... priorities[slot] = Math.Pow(tdError + 1e-6, alpha) as transitions arrive and are re-scored ...

double total = priorities.TotalWeight;
double last = Math.BitDecrement(total); // Select takes [0, TotalWeight): keep rounding off the end
Span<int> batch = stackalloc int[32];
for (int j = 0; j < batch.Length; j++)
    batch[j] = priorities.Select(Math.Min(total * ((j + rng.NextDouble()) / batch.Length), last));
```

`new DynamicWeightedSampler(count)` starts with every weight zero, which is the natural state for a
replay buffer that fills over time. Drawing while every weight is zero throws
`InvalidOperationException` without advancing the generator. A zero weight is never drawn and never
selected. A weight that is negative, `NaN` or infinite is rejected, by the constructor and the indexer
alike.

### How it works

It is a **sum tree**: an implicit complete binary tree in one `double[]`, with the weights as its
leaves and each internal node holding the sum of its two children. An update writes a leaf and
recomputes the `log₂ n` nodes above it. A draw scales a uniform by the root and walks down. At each
node it goes left if the target falls inside the left child's sum, and otherwise subtracts that sum and
goes right.

Two choices make it exact where the hand-rolls are not:

- **No drift.** Every node on an update's path is recomputed from its two children; none is patched by
  a delta. So the tree is always exactly what a one-pass build from the current weights would produce,
  bit for bit, however many updates came before. The tests and the nightly fuzz target pin this. A
  hand-roll that keeps its total with `total += newWeight - oldWeight` accumulates rounding error on
  every update. Eventually its total disagrees with its weights, and a draw can land on a zero weight
  or walk off the end of the array.
- **Zero weights are unreachable.** The descent never enters a child whose sum is zero. That holds even
  when rounding nudges the target a few ulps past a left sum whose right sibling is empty.

The total is a plain sum, so unlike `AliasTable` it must stay finite. A constructor whose weights sum
past `double.MaxValue` throws, and an update that would push the total past it throws and is rolled
back, which leaves the sampler exactly as it was.

The memory cost is one `double` per node, for twice the outcome count rounded up to a power of two:
16 to 32 bytes per outcome. Nothing is allocated after construction. `MaxCount` is 2^29.

There are two hand-rolls to measure it against, and both are `O(n)` per step: a prefix-sum array
patched from the changed index on every update and searched with `Array.BinarySearch` per draw, and
a weight array with a running total, walked linearly per draw. A local run (Apple M4, .NET 10), with
1,000 operations per invocation on one `Pcg32` stream, measured:

| Outcomes | Update then draw (the workload) | Draw only, vs prefix sums | Update only, vs the linear scan's `O(1)` |
|---|---|---|---|
| 100 | **1.27× slower** than the linear scan (71 ns against 56) | 1.10× faster | 1.3× slower |
| 10,000 | **11.5× faster** than the better hand-roll (126 ns against 1.45 µs) | 1.16× faster | 2.0× slower |
| 1,000,000 | **718× faster** (187 ns against 134 µs) | 1.29× faster | 3.6× slower |

The issue set two bars before it was built: at least 10× at 10,000 outcomes, which it clears, and at
least 2× at 100, which it **misses**. At 100 outcomes a linear walk is a few dozen predictable adds,
and the tree's seven dependent levels cost more than that. Somewhere between 100 and 10,000 outcomes
the tree takes over; that range was not swept. Neither side allocates.

### Surface

| Member | Notes |
|---|---|
| `DynamicWeightedSampler(int count)` | Every weight zero. Throws `ArgumentOutOfRangeException` (`ParamName` `"count"`) outside `[1, MaxCount]`. |
| `DynamicWeightedSampler(ReadOnlySpan<double> weights)` | `O(n)`. Throws `ArgumentException` (`ParamName` `"weights"`) on an empty span, a span longer than `MaxCount`, a negative / `NaN` / infinite weight, or weights that sum past `double.MaxValue`. All zeros is allowed. The span is not retained. |
| `this[int index]` | Get `O(1)`; set `O(log n)`. Set throws `ArgumentException` (`ParamName` `"value"`) on a negative / `NaN` / infinite weight or one that would overflow the total, and leaves the sampler unchanged. `-0` is stored as `+0`. |
| `Sample<TRng>(ref TRng rng)` | One draw, `O(log n)`, using exactly one `NextUInt64()`. Throws `InvalidOperationException` when every weight is zero. |
| `Sample<TRng>(ref TRng rng, Span<int> destination)` | Fills the span with independent draws, one `NextUInt64()` per element. An empty span leaves the generator untouched. |
| `Select(double position)` | The outcome whose slice contains `position`, `O(log n)`. Throws `ArgumentOutOfRangeException` unless `0 <= position < TotalWeight`. |
| `TotalWeight` | The sum of the weights, `O(1)`. Always finite. |
| `Count`, `MaxCount` | The number of outcomes, and its limit (2^29). |
| `Clear()` | Sets every weight to zero, `O(n)`. |

Draws are reproducible: the same weights, generator and seed give the same sequence. Not thread-safe
for writes. Any number of threads may draw, select and read weights at once while nothing writes, each
with its own generator.

## KllSketch

A mergeable quantile sketch with a **rank**-error guarantee, for any `IComparable<T>`: the KLL
sketch of Karnin, Lang and Liberty (FOCS 2016), the one Apache DataSketches recommends.

```csharp
// The median and p99 of a day's event timestamps, and the fraction before noon.
var sketch = new KllSketch<DateTimeOffset>();

foreach (DateTimeOffset seen in events)
{
    sketch.Add(seen);
}

DateTimeOffset median = sketch.GetQuantile(0.5);
DateTimeOffset p99 = sketch.GetQuantile(0.99);
double beforeNoon = sketch.GetRank(noon);
```

`DDSketch` answers half of the quantile question. It takes `double` only, and it promises the
*value*: the reported p99 is within a relative `α` of the true one. `KllSketch<T>` answers the other
half. It takes strings, timestamps, `decimal`, version numbers or any other `IComparable<T>`, and it
promises the *rank*: the value it reports for quantile `q` sits within about `±ε · Count` positions
of rank `⌊q · (Count − 1)⌋` in the sorted stream. That holds where a relative bound says little:
near zero, across mixed signs, and on discrete data where one value spans thousands of ranks. It is
also the bound a "what fraction was below *x*?" question needs, and `GetRank` answers that directly.
Every value the sketch reports is one it was fed.

### How it works

The sketch is a stack of *compactors*. Level `h` holds values that each stand for `2^h` values of the
stream. New values go into level 0. When the buffer is full, the lowest level at or over its
capacity is sorted and every other value of it is kept, with a coin flip choosing the odd or even
half. The survivors merge into the sorted level above with their weight doubled. An odd value is held
back at its own weight, so the total weight is always exactly `Count`. Capacities shrink by `2/3` per
level down from `K` at the top, with a floor of 8. The geometric part sums to under `3K`, and each
level (one per doubling of the stream past `K`) adds at most the floor, so the stack retains at most
about `3K + 8 · log₂(Count / K)` values. At the default `K = 200` that is **614 after a million values**
and 639 after ten million. At a small `K` the log term dominates: `K = 8` retains 156 after ten million,
not 24, so size a small-`K` sketch by it. All levels share one
buffer, so adding a value allocates nothing except when the stack grows a level, which happens
`O(log Count)` times.

A query sorts the retained values with their weights into a cached view, in `O(R log R)` over the
`R` retained values, so its cost grows with `Count` only through the footprint's log term. Every query
until the next compaction then reads that view by binary search, and an `Add` that does not compact
patches it in place in `O(R)`.

### Accuracy

The error is probabilistic over the coin flips and depends only on `K`. Over a million values at the
default `K = 200`, the worst normalized rank error across uniform, lognormal, ascending, descending
and 20-value-tie streams was **1.07%** (five seeds each, 1,001 quantiles per run). Doubling `K`
roughly halves it. Until the stream outgrows the first compaction, after `K` values, nothing has
been discarded and every answer is exact. `GetQuantile(0)` and `GetQuantile(1)` return the exact
`Min` and `Max`, which the sketch tracks beside the compactors. `Min` and `Max` are themselves
exact.

The coin comes from a `Pcg32` seeded at construction. Two sketches built with the same `K` and seed
and fed the same stream are identical. The unseeded constructors use a fixed default seed. The
guarantee assumes the stream does not depend on the coin flips: someone who knows the seed can craft
a stream that defeats it, so seed from a secret when the input is adversarial.

### Surface

| Member | Notes |
|---|---|
| `KllSketch<T>()` / `(int k)` / `(int k, ulong seed)` | `k` in `[8, 65535]`, default `200`. `T : IComparable<T>`. |
| `Add(T value)` / `Add(ReadOnlySpan<T> values)` | `null` is rejected with `ArgumentNullException`; the span form has added the values before it. |
| `GetQuantile(double quantile)` | A value whose rank is within the error of `⌊q · (Count − 1)⌋`. `q` in `[0, 1]`, `NaN` rejected. |
| `GetQuantiles(ReadOnlySpan<double>, Span<T>)` | Several at once into a caller-owned span. For `T = double` the destination must not overlap the quantile list. |
| `GetRank(T value)` | The estimated fraction of the stream at or below `value`, from `0` to `1`. |
| `Merge(KllSketch<T> other)` | Folds another sketch in, level by level. `other` is unchanged and may be this sketch. A different `K` is accepted: this sketch keeps its own, and the result is no more accurate than the coarser input. |
| `Count` / `IsEmpty` / `RetainedCount` / `K` | Values consumed, whether there are none, values held (the footprint), and the accuracy parameter. |
| `Min` / `Max` | Exact. Throw `InvalidOperationException` on an empty sketch, as `GetQuantile` and `GetRank` do. |
| `Clear()` | Empties the sketch, releases its references and shrinks the buffer back to one level. |

Values are ordered by `Comparer<T>.Default`. For `string` that is the **current culture's** order, as
it is for `SortedSet<string>`. For `double`, `NaN` sorts below every number. The type is not
thread-safe, including for concurrent readers, because a query may build the cached view.

### Against the BCL

The BCL has no quantile type. The alternative is the one `DDSketch` is measured against: keep every
value in a `List<T>`, then sort and index. A local BenchmarkDotNet run (Apple M-series, .NET 8) at
100,000 lognormal doubles measured:

- **Ingest, then read p50 / p90 / p99**: **2.2× faster**, allocating 44 KB against 2.1 MB.
- **Query on a moving stream** (1,000 more values, a p99 after each): **5.5× faster**, 1.06 µs a
  value against 5.8 µs. The baseline here is the careful one: a list kept sorted, one `BinarySearch`
  and one `Insert` per value. Re-sorting a copy per query would lose by three orders of magnitude and
  is not the fair comparison. An `Add` that does not compact patches the sketch's cached view in
  place, so the cost is mostly the full re-sort that follows each compaction. Deep stacks compact
  more often: after millions of values the sketch measured about 2 µs a value, while the list's cost
  keeps growing with its length.
- **Add**: **13× slower** than a list append. See below.

The CI-tracked numbers are on the [dashboard](https://marius-bughiu.github.io/Celerity/dev/bench/).

## Where these lose

Celerity documents its tradeoffs rather than claiming a blanket win. All of these are on the
[benchmark dashboard](https://marius-bughiu.github.io/Celerity/dev/bench/), including the arms they
lose:

- **`DDSketch.Add` is slower than a `List<double>` append**, and should be — appending is a bounds
  check and a store, and the sketch pays a `log()` and a `ceil()` on top of its own store.
- **`DDSketch` loses badly to a pre-sorted array** when nothing has changed since the last query.
  If the data is static and fits in memory, sort it once and index. That arm is charted
  (`QueryPresorted`) rather than left out.
- **`DDSketch` is not exact**, and its guarantee is relative. Near zero a relative error is a very
  small absolute one, and far from zero a large one. That is the right shape for latencies and
  sizes, and the wrong shape for a value that can be any magnitude with equal significance.
- **`ReservoirSampler` has no `Merge`**, for the reason above.
- **`ReservoirSampler` loses on short streams.** Algorithm L pays several transcendentals per
  replacement, and at a thousand items that is most of the work: CI measures it **6.2× slower**
  than materializing and shuffling. By a hundred thousand it is **1.7× faster** and holds 100
  items instead of 100,000. The crossover is around ten thousand — below that, materialize.
- **`WeightedReservoirSampler` loses on short streams**, for the same reason as the uniform one:
  every replacement pays several transcendentals, and the A-Res hand-roll it replaces pays one
  logarithm an item. With a 100-item sample, a local run (Apple M4, .NET 10) measured it **1.4×
  slower** per item and **1.3× slower** through the span overload at a thousand items. At a
  hundred thousand it was **4.1× and 5.5× faster**. A Stopwatch sweep put the crossover at about
  3,000 to 5,000 items, which is 30 to 50 times the capacity. Below that, the hand-roll is cheaper,
  and both hold only `k` items.
- **`RollingQuantile`'s margin is narrow on a small window.** Against the careful sorted-array
  hand-roll, a local run (Apple M-series, .NET 10) measured **2.5× faster at a 1,000-value window,
  5.0× at 10,000 and 32× at 100,000**, and still about 2× at 16 and 100. No crossover turned up, but
  below a few hundred values the whole sample costs tens of nanoseconds either way, so pick the
  type there for the code it saves rather than the time.
- **`RollingQuantile` answers one quantile, and holds the window.** It is `w` values plus `2w`
  integers, against `DDSketch`'s fixed footprint. A second quantile over the same window needs a
  second instance and a second copy of the window.
- **`AliasTable`'s build loses to the prefix-sum pass**: 8.6× at 100 outcomes, 8.7× at 10,000 and
  12× at 1,000,000. It normalizes, sums, rounds and pairs, where the idiom just accumulates. Below roughly `n / 10` draws per build, the prefix
  sums are cheaper overall. The table is also fixed: changing a single weight means rebuilding it.
- **`DynamicWeightedSampler` loses at 100 outcomes.** When every step updates a weight and draws,
  a linear walk over a hundred weights is cheaper than seven dependent tree levels: a local run
  (Apple M4, .NET 10) measured it **1.27× slower** than that hand-roll, against the **2× faster** the
  issue asked for. It is 11.5× faster at 10,000 and 718× at a million. Its update alone is always
  slower than the linear scan's `O(1)` running-total adjustment (1.3–3.6×), which is the price of a
  total that cannot drift. When the weights never change, `AliasTable` draws faster.
- **`KllSketch.Add` is 8–13× slower than a `List<T>` append.** Every few values it sorts and
  halves a level, and that is most of its cost. At a thousand values it also loses the queries:
  **1.9× slower** than a sorted list's insert-and-index on a moving-stream p99, and **1.5× slower**
  end to end, because a thousand-value list is cheap to keep sorted and the sketch's ~600-value view
  is nearly as large. It pulls ahead once the stream is many times `3K`, and its footprint stays
  fixed while the list's grows. Against a pre-sorted array, like `DDSketch`, it loses outright.
- **`KllSketch` is approximate, and its bound is probabilistic.** About 1% of the stream at
  `K = 200`, but no hard maximum: a run of unlucky coin flips can exceed it. When the values are
  `double` and a *relative* bound is the one wanted, `DDSketch` is the better fit.
- **`RunningStatistics` is slower than LINQ, measurably.** CI puts `Moments` at **1.9× the
  two-pass LINQ shape** at both sizes, because the accumulator maintains all four moments on
  every `Add` while that caller reads two. It buys a single pass over a stream it never
  retains, and an answer the cheaper `sum` / `sumOfSquares` shortcut gets wrong — not speed.
- **`RunningCovariance.Add(x, y)` one pair at a time is no faster than appending to a list.** A local
  run measured it **1.22× slower** than a `List<(double, double)>` append at a thousand pairs and
  about even (1.16× faster) at a hundred thousand. Its per-pair win is memory that stays flat, not
  speed. Hand it spans when the data is already in memory: that path is 6.0–6.6× faster than LINQ.

The numbers above are the CI-tracked ones from the
[dashboard](https://marius-bughiu.github.io/Celerity/dev/bench/), except `RollingQuantile`'s,
`WeightedReservoirSampler`'s, `RunningCovariance`'s and `DynamicWeightedSampler`'s, which come from the local runs named in their bullets. The
dashboard charts `RollingQuantile`'s 1,000- to 100,000-value windows but not the 16- and 100-value
ones, and `RunningCovariance`'s CI figures will appear there after its first run on `main`. The losing arms are charted next to
the winning ones so the crossovers can be read off rather than guessed.

## See also

- [Collections API](collections.md) — including the sketches (`HyperLogLog`, `CountMinSketch`,
  `TopKSketch`, `MinHashSketch`, `ThetaSketch`) that summarize a stream's *cardinality*, *frequencies* and
  *overlap with another stream* rather than its distribution.
- [Utilities API](utilities.md) — the seedable struct PRNGs that the samplers and `AliasTable` draw from.
- [Testing & coverage](../testing.md) — the fuzz targets. `DDSketch`, `RunningStatistics`,
  `RollingQuantile` and `KllSketch` reconcile against exact oracles, and `AliasTable` against its weights over an
  evenly spaced sweep of generator outputs. `DynamicWeightedSampler` does the same after thousands of
  updates, and also against a one-pass rebuild that it must match bit for bit. The two samplers' are invariant fuzzing, because their
  distributions cannot be measured from a single case. The unit tests check `WeightedReservoirSampler`'s
  distribution against exact successive-sampling probabilities.
