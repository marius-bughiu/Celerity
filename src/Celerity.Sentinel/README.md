# Celerity.Sentinel

Streaming **abuse / heavy-hitter detection in fixed memory** — flag the busiest IPs, tokens, or request fingerprints no matter how many distinct keys the stream contains. Built on [Celerity](https://github.com/marius-bughiu/Celerity)'s probabilistic sketches, generic over your key type and a zero-cost, JIT-inlined hasher.

```bash
dotnet add package Celerity.Sentinel
```

> **Note:** On .NET 8/9, install version 3.6.x instead — see [migration](../../docs/migration.md#upgrading-from-36x-to-37x).

## The categorical win: survives instead of crashing

A naive `Dictionary<string,int>` (or `ConcurrentDictionary`) request counter stores one entry per distinct key — so an attacker rotating through millions of keys grows it without bound until the process OOMs. Celerity.Sentinel is sized **once** (a couple of MB at the defaults) and **never grows with cardinality**, so it survives exactly the adversarial input that kills the exact counter — while still surfacing the true heavy hitters.

One `Observe(key)` fans the key into four bounded sketches:

| Signal | Structure | Guarantee |
|---|---|---|
| per-key **rate** | `CountMinSketch` | never underestimates |
| **top offenders** | `TopKSketch` (Space-Saving) | `O(k)` memory; a full report never misses a key above `Total / OffenderCapacity` (higher after a merge, see below) |
| **distinct volume** | `HyperLogLog` | ~0.8% error from 16 KB |
| **first-seen** (new key) | `BloomFilter` | no false negatives |

## Usage

```csharp
using Celerity.Sentinel;

var sentinel = new StringAbuseTracker();   // string keys, StringXxHash3Hasher

foreach (var request in requests)
{
    ObservationResult r = sentinel.Observe(request.ClientIp);
    if (r.IsFirstSeen) ApplyNewClientFriction(request);
    if (r.EstimatedCount > threshold) Throttle(request);
}

AbuseReport<string> report = sentinel.Snapshot(topN: 20);
foreach (Offender<string> o in report.Offenders)
    Console.WriteLine($"{o.Key}: ~{o.EstimatedCount} (±{o.Error})");
Console.WriteLine($"{report.DistinctKeys:N0} distinct clients, {report.TotalObservations:N0} requests");
```

Generic over any key type:

```csharp
var byId = new AbuseTracker<long, Int64WangNaiveHasher>();
```

## Tuning

Every knob lives on `AbuseTrackerOptions`, accepted by each tracker constructor. Each one sizes a fixed
structure, so the whole footprint is chosen here and then never grows with key cardinality:

```csharp
var sentinel = new StringAbuseTracker(new AbuseTrackerOptions
{
    RateEpsilon = 0.001,              // Count-Min relative error; smaller widens the sketch
    RateConfidence = 0.99,            // chance a rate estimate stays inside that bound
    OffenderCapacity = 128,           // Space-Saving k — the divisor in the table above
    DistinctPrecision = 14,           // HyperLogLog registers: 2^14 bytes ≈ 16 KB, ≈0.8% error
    TrackFirstSeen = true,            // maintain the Bloom first-seen filter
    ExpectedDistinctKeys = 1_000_000, // what that filter is sized for
    FirstSeenFalsePositiveRate = 0.01,
});
```

Those are the defaults, so `new StringAbuseTracker()` is the block above. To `Merge`, two trackers need the
same first-seen setting and identical sketch geometry — the shape the options size, not the option values
themselves, so nearby `RateEpsilon` values that round to the same width still merge, and `OffenderCapacity`
may differ freely (Space-Saving has no exact merge, so `Merge` re-observes the other side's offenders). Building
both from equal options is the simple way to guarantee it. A mismatch throws `ArgumentException` before
anything is written, so the tracker you merged into is left exactly as it was.

## Concurrency: per-core striping + merge

A single tracker is single-threaded (like every Celerity collection). For real edge QPS, use `StripedAbuseTracker` — independent lanes with no lock on the observe path, rolled up on demand:

```csharp
var striped = new StringStripedAbuseTracker(laneCount: Environment.ProcessorCount);

// each producer observes into a lane it exclusively owns:
striped.Observe(coreIndex, request.ClientIp);

// a coordinator periodically rolls the lanes up (quiesce or coordinate first):
AbuseReport<string> report = striped.Snapshot(topN: 20);
```

Merges are **exact** for rate / distinct / first-seen and use the standard Space-Saving approximation for offenders: a merge takes over only the offenders the other tracker still monitors, so rolling up the lanes doubles the limit above which no key is missed. The same `Merge` primitive rolls up per-shard trackers across a fleet.

A rollup merges the lanes into one extra tracker that `Snapshot` keeps and reuses, so frequent rollups allocate only the report and up to `laneCount + 2` temporary lists of at most `OffenderCapacity` offenders: the striped tracker costs `laneCount + 1` trackers of memory, not a fresh couple of megabytes per call.

## Windowing

Rate and offender counts are cumulative. For a time-windowed rate, reset on a tumbling interval with `Clear()` (or swap in a fresh instance).

## Why managed (and not a native binding / Redis)

The update path is maximally chatty — one or more sketch bumps per request over a managed key hashed by an inlined struct hasher. There is no in-process native sketch library to bind, and RedisBloom is an out-of-process network hop *per update* that cannot keep pace at edge QPS. The value — bounded, GC-friendly memory under adversarial key rotation, generic over the caller's fingerprint type — is something a native library working over flat buffers cannot express.

Part of the [Celerity](https://github.com/marius-bughiu/Celerity) family.
