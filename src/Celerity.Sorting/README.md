# Celerity.Sorting

Non-comparison sorts and selection over primitive keys, an ordinal string
sort, a stable k-way merge of sorted runs, and a stable, run-adaptive
comparison sort. Part of the
[Celerity](https://github.com/marius-bughiu/Celerity) family of high-performance
.NET libraries.

`Array.Sort` / `MemoryExtensions.Sort<T>` route through a **scalar comparison
introsort** for primitive keys on every current runtime — there is no radix,
counting, or selection path anywhere in the BCL. And the BCL structurally cannot
add one: `Array.Sort` is contractually in-place, while a radix sort needs `O(n)`
scratch. That is exactly the flexibility-for-speed trade Celerity exists to make.

> **Note:** On .NET 8/9, install version 3.6.x instead — see [migration](../../docs/migration.md#upgrading-from-36x-to-37x).

## What's in the box

- **`RadixSort`** — LSD radix over `uint` / `int` / `ulong` / `long` / `float` /
  `double`: four (32-bit) or eight (64-bit) counting passes with purely
  sequential reads, **no comparisons and no data-dependent branches**. Keys
  alone, keys with a parallel payload, or `ArgSort` — an index permutation that
  ranks without moving a wide payload. **Stable.**
- **`CountingSort`** — bounded key ranges (`byte`, `ushort`, or `int` over a
  declared `[min, max]`): one histogram pass and one run-fill, `O(n + range)`,
  for the shape that enum ordinals, bucket ids and quantized scores take. The
  keys-only forms never move an element twice.
- **`PartialSort`** — `Select` / `Sort` are an `O(n)` in-place introselect for
  the *k* smallest; `TopK` is an `O(n log k)` bounded heap over a read-only span.
- **`StringSort`** — an **ordinal** sort for strings (UTF-16 code unit order,
  the same as `StringComparer.Ordinal`): a multikey quicksort that partitions on
  the next four characters packed into one integer, so a shared prefix such as
  `tenant:42:user:` is read once per partition level rather than once per
  comparison. Keys alone, keys with a payload, or `ArgSort`. **Stable**, nulls
  first, and a per-depth budget so no pivot sequence makes it quadratic.
- **`KWayMerge`** — a **stable** k-way merge of already-sorted runs through a
  loser tree, at most `⌈log₂ k⌉` comparisons per element: runs packed in a span
  into a destination span, or sequences lazily in `O(k)` memory. .NET has no
  multiway merge; the hand-roll is a `PriorityQueue` that sifts on every
  dequeue and enqueue and is not stable.
- **`StableSort`** — a **stable** comparison sort for records ordered by a
  `struct` comparer, in place, keys alone or with a payload. Every BCL sort
  over an array or span is an unstable introsort; the stable route, LINQ
  `OrderBy`, allocates on every call. It is **run-adaptive** (Powersort): it
  finds and merges the runs already in the input, so a sorted list after a
  few edits, or sorted batches concatenated, costs close to a linear pass.

`RadixSort` and `CountingSort` provide **`SortWithScratch` forms that allocate
nothing** for their sorts that need pooled buffers, so a hot loop supplies its
buffers once instead of renting per call. Byte keys-only counting sort already
allocates nothing and needs no scratch twin. `ArgSort` has no scratch overload;
for two or more keys it rents three buffers. (`Sort` is the convenience form;
the two names are kept apart so `Sort(keys, values)` always means key-and-payload,
the way `Array.Sort(keys, items)` does.) `PartialSort` has no scratch overloads —
it needs no scratch and allocates nothing in any form.

## Where it wins, and where it does not

Celerity documents its tradeoffs rather than claiming a blanket win:

- **`RadixSort` loses below a few hundred elements** — the fixed cost of the
  histogram pass dominates. Use `Array.Sort` for small spans; the crossover is a
  measured number on the
  [benchmark dashboard](https://marius-bughiu.github.io/Celerity/dev/bench/),
  which sweeps from 100 to 1,000,000 elements precisely so it can be read off.
- **`CountingSort` loses once `range` approaches `n`** — the histogram costs
  `range` no matter how few elements there are. Rule of thumb: `range ≲ n`.
- **`StringSort` is up to 19% slower (0.84x) on input that is nearly, but not exactly, in
  order** (exactly ordered input is caught by one scan and left alone), and gains
  only about 1.4x on mostly-duplicate input against 2.4–2.9x on distinct keys. It is ordinal only: for a
  culture-aware or case-insensitive order, use `Array.Sort` with a comparer.
- **`PartialSort` is not asymptotically better than LINQ.** `OrderBy().Take(k)`
  has applied its own partial-sort optimization since .NET 6. The win is that
  this works on a span in place, allocates nothing, boxes no comparer, and
  materializes no intermediate sequence.
- **`KWayMerge` wins where a comparison costs something** — 1.93x over the
  `PriorityQueue` hand-roll on 16 runs of strings — but only 1.15x on `int`
  keys, and for in-memory primitive keys `RadixSort` over the concatenation
  beats any merge.

- **`StableSort` wins by its margin on partly ordered input** (1.69–3.80x LINQ
  `OrderBy` at 100,000 records) and by a modest one on random input (1.21x).
  With an expensive comparison and no order in the input it is only about
  1.15x LINQ, and the unstable `Span.Sort` can be 5% faster. When stability is
  not needed, introsort is fine; for primitive keys use `RadixSort`, for
  ordinal strings `StringSort`.

## Two deliberate floating-point divergences

`RadixSort` orders `float` / `double` keys by their (transformed) bit pattern, so:

- **`NaN` keys sort by sign bit** — sign-bit-set NaNs before every number, the
  rest after — where `Array.Sort` moves every NaN to the front.
- **`-0.0` sorts before `+0.0`**, where the BCL comparer calls them equal.

Filter or normalize NaNs first if you need the BCL's placement.

## Quick start

```bash
dotnet add package Celerity.Sorting
```

```csharp
using Celerity.Sorting;

// Ten million ids, sorted with four branch-free passes.
int[] ids = LoadIds();
RadixSort.Sort(ids.AsSpan());

// Sort ids and carry a parallel payload, allocating nothing in the hot loop.
int[] keyScratch = new int[ids.Length];
string[] valueScratch = new string[ids.Length];
RadixSort.SortWithScratch(ids.AsSpan(), names.AsSpan(), keyScratch, valueScratch);

// Rank without moving a wide payload.
int[] order = new int[ids.Length];
RadixSort.ArgSort(ids, order);

// A million URLs, ordinal order, stable.
StringSort.Sort(urls.AsSpan());

// The 10 worst offenders out of a million, without touching the source.
int[] worst = new int[10];
PartialSort.TopK<int>(latencies, worst);

// Merge 16 shards' already-sorted results, keeping equal keys in shard order.
string[] merged = new string[shardRows.Length];
// OrdinalComparer is a struct IComparer<string> calling string.CompareOrdinal.
KWayMerge.Merge(shardRows, shardLengths, merged.AsSpan(), default(OrdinalComparer));
```

See the [sorting API reference](https://github.com/marius-bughiu/Celerity/blob/main/docs/api/sorting.md)
for full docs and runnable examples.

## License

MIT
