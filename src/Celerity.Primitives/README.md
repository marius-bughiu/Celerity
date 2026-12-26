# Celerity.Primitives

Low-level, allocation-free primitives that fill genuine BCL gaps. Part of the
[Celerity](https://github.com/marius-bughiu/Celerity) family of high-performance
.NET libraries.

Every type here ships only because it beats its BCL counterpart on a documented
workload — Celerity deliberately does **not** reimplement what
`System.Numerics.BitOperations` / `TensorPrimitives` already inline.

## What's in the box

- **`FastUtils.FastMod` / `FastDiv`** — Lemire reciprocal modulo & division by a
  runtime-constant divisor; 2–4× over `%` / `/` for repeated mod by the same
  divisor (hash buckets, ring buffers, sharding). The BCL's equivalent is
  `internal`-only.
- **`FastUtils.CountDigits` / `Log10`** — exact integer base-10 digit count for
  buffer sizing and column alignment (the BCL's LZCNT-based one is `internal`;
  `Math.Log10` mis-rounds at exact powers of ten).
- **`FastUtils.NextPowerOfTwo`** — rounds up to the next power of two.
- **Struct PRNGs** — value-type, seed-deterministic `SplitMix64`,
  `Xoshiro256StarStar`, `Xoroshiro128Plus`, `WyRand`, `Pcg32`, all implementing
  the one-method `IRandomSource`, with a zero-cost `RandomSourceExtensions`
  surface (`NextDouble`/`NextInt`/`NextBytes`/…). No heap, no virtual dispatch,
  no legacy seeded fallback like `System.Random`.
- **`VarInt`** — span-based LEB128 + zig-zag `Try(Write|Read)` over
  `Span<byte>`, bounds-safe and allocation-free (the BCL's 7-bit codec is bound
  to `BinaryReader`/`BinaryWriter`).
- **`StreamVByte`** — SIMD bulk compression for spans of `uint` (the Stream
  VByte format): one to four bytes a value, with the lengths in a separate
  control stream so decoding shuffles four values per `Vector128` step with no
  branch on the data. On an Apple M4 it decodes mixed-width values 26–36x
  faster than a `VarInt` loop over the same data. `EncodeDelta` /
  `DecodeDelta` store differences for sorted data. Truncated input throws
  before anything is written.
- **`EditDistance`** — the Levenshtein distance between two `char` or `byte`
  spans, which the BCL does not have. Bit-parallel (Myers), 64 cells of the
  table per step: on an Apple M4, 24x faster than a careful hand-rolled table on
  unrelated 64-character strings and 58x at 1,024, with no allocation.
  `TryLevenshtein` takes a limit and stops early. The hand-roll is faster on
  unrelated strings of about 4 characters.
- **`FastGuid` / `GuidV7Generator`** — fast non-crypto random GUID v4 and
  RFC 9562 **big-endian** v7 (sortable, DB-index-friendly). *Not* for security —
  use `Guid.NewGuid()` for unguessable IDs.
- **`SortedSpan`** — set algebra over **already-sorted** spans: `Intersect` /
  `Union` / `Except` into a caller-owned `Span<T>`, plus allocation-free
  `IntersectCount` / `Overlaps`. The BCL has no set operation over spans at all,
  so the alternatives (`HashSet<T>.IntersectWith`, LINQ `Intersect`) allocate a
  table and hash every element; a two-cursor merge is **4.2× faster at 1M × 1M
  with zero allocation**, and **257× faster** on the asymmetric 1k × 10M shape
  where it gallops. Inputs **must** be sorted ascending — unsorted input
  silently returns a wrong answer. Only Debug builds of Celerity itself assert
  the precondition; the published NuGet package never checks it, even in a Debug consumer.
- **`ValueListBuilder<T>`** — a `ref struct` list for temporary results that
  starts in caller scratch (`stackalloc`) and spills into `ArrayPool<T>.Shared`
  rentals returned on `Dispose`, so build-read-discard allocates nothing. The
  runtime's own `ValueListBuilder<T>` is `internal`. Do not copy it (pass by
  `ref`), and do not hold a span across a call that can grow it.
- **`MortonCurve` / `HilbertCurve`** — space-filling curves: map a 2-D or 3-D
  integer coordinate to one `ulong` whose ordering keeps nearby points nearby,
  and back. `BitOperations` has no bit-interleave and the BCL has no Hilbert
  anything, so sorting a point set into a cache-coherent layout, packing a
  bounding-volume index, or building a tile key all start with hand-written
  magic numbers today. Morton is the cheap default; Hilbert costs a loop over
  the bit levels and buys the property Morton cannot give — consecutive indices
  are always neighbouring cells.

See the [utilities API reference](https://github.com/marius-bughiu/Celerity/blob/main/docs/api/utilities.md)
for full docs and runnable examples.

## License

MIT
