// Native AOT smoke test for Celerity (#32).
//
// This console app constructs every public collection type in Celerity.Collections
// and a representative spread of hashers, primitives, sorts, statistics and the
// showcase-tier packages, so that `dotnet publish /p:PublishAot=true` is forced to
// compile each generic instantiation down to native code. It is run by the AOT CI
// job: a non-zero exit code (any failed assertion) fails the build, proving the
// library works end-to-end under Native AOT, not just that the static analyzers
// are happy.
//
// A type that is not constructed here is not rooted by the publish, so adding a
// collection means adding a section below. See docs/aot.md for what the smoke test
// covers and what it still does not.

using Celerity;
using Celerity.Cardinality;
using Celerity.Collections;
using Celerity.Hashing;
using Celerity.Primitives;
using Celerity.Ring;
using Celerity.Sentinel;
using Celerity.Sorting;
using Celerity.Statistics;

int failures = 0;

void Check(bool condition, string message)
{
    if (!condition)
    {
        Console.Error.WriteLine($"FAIL: {message}");
        failures++;
    }
}

// IntDictionary (default Int32WangNaiveHasher) — indexer, TryAdd/Add, TryGetValue,
// Remove, zero-key out-of-band slot, struct enumerator.
{
    var d = new IntDictionary<int>();
    d[42] = 1;
    d[42]++;
    Check(d.TryAdd(7, 100), "IntDictionary.TryAdd new key");
    Check(!d.TryAdd(7, 999), "IntDictionary.TryAdd duplicate");
    d.Add(8, 200);
    d[0] = 99; // zero key is a legitimate value, not the empty sentinel
    Check(d.TryGetValue(42, out var v) && v == 2, "IntDictionary indexer round-trip");
    Check(d[0] == 99, "IntDictionary zero-key round-trip");
    Check(d.Remove(7), "IntDictionary.Remove");
    var sum = 0;
    foreach (var kvp in d) sum += kvp.Value;
    Check(sum == 2 + 200 + 99, "IntDictionary enumeration");
    Check(d.Count == 3, "IntDictionary count");
}

// LongDictionary (default Int64WangNaiveHasher) — upper-32-bits distinctness.
{
    var d = new LongDictionary<string>();
    d[1L << 40] = "high";
    d[1L] = "low";
    Check(d.Count == 2, "LongDictionary distinct upper/lower bits");
    Check(d.TryGetValue(1L << 40, out var v) && v == "high", "LongDictionary round-trip");
}

// CelerityDictionary with a spread of hashers.
{
    var byGuid = new CelerityDictionary<Guid, string, GuidHasher>();
    var id = Guid.NewGuid();
    byGuid[id] = "alice";
    byGuid[Guid.Empty] = "empty"; // out-of-band default-key slot
    Check(byGuid[id] == "alice", "CelerityDictionary<Guid> round-trip");
    Check(byGuid[Guid.Empty] == "empty", "CelerityDictionary<Guid> empty-key slot");

    var byStr = new CelerityDictionary<string, int, StringMurmur3Hasher>();
    byStr["hello"] = 1;
    byStr["Ł"] = 2; // non-ASCII, distinct from low-byte-equal chars
    Check(byStr.TryGetValue("hello", out var hv) && hv == 1, "CelerityDictionary<string> round-trip");

    var fnv = new CelerityDictionary<string, int, StringFnV1AHasher>();
    fnv["a"] = 1;
    Check(fnv.ContainsKey("a"), "CelerityDictionary<string, StringFnV1AHasher>");

    var fnv1 = new CelerityDictionary<string, int, StringFnV1Hasher>();
    fnv1["A"] = 1;
    fnv1["Ł"] = 2; // FNV-1 full-width fold keeps upper-byte-distinct keys separate
    Check(fnv1.ContainsKey("Ł") && fnv1.Count == 2,
        "CelerityDictionary<string, StringFnV1Hasher>");

    var fnvFull = new CelerityDictionary<string, int, StringFnV1AFullHasher>();
    fnvFull["A"] = 1;
    fnvFull["Ł"] = 2; // full-width fold keeps upper-byte-distinct keys separate
    Check(fnvFull.ContainsKey("Ł") && fnvFull.Count == 2,
        "CelerityDictionary<string, StringFnV1AFullHasher>");

    var fnv64 = new CelerityDictionary<string, int, StringFnV1A64Hasher>();
    fnv64["A"] = 1;
    fnv64["Ł"] = 2; // 64-bit full-width fold keeps upper-byte-distinct keys separate
    Check(fnv64.ContainsKey("Ł") && fnv64.Count == 2,
        "CelerityDictionary<string, StringFnV1A64Hasher>");

    var fnv1_64 = new CelerityDictionary<string, int, StringFnV164Hasher>();
    fnv1_64["A"] = 1;
    fnv1_64["Ł"] = 2; // FNV-1 64-bit full-width fold keeps upper-byte-distinct keys separate
    Check(fnv1_64.ContainsKey("Ł") && fnv1_64.Count == 2,
        "CelerityDictionary<string, StringFnV164Hasher>");

    var oaat = new CelerityDictionary<string, int, StringJenkinsOaatHasher>();
    oaat["A"] = 1;
    oaat["Ł"] = 2; // one-at-a-time full-width mix keeps upper-byte-distinct keys separate
    Check(oaat.ContainsKey("Ł") && oaat.Count == 2,
        "CelerityDictionary<string, StringJenkinsOaatHasher>");

    var djb2 = new CelerityDictionary<string, int, StringDjb2Hasher>();
    djb2["A"] = 1;
    djb2["Ł"] = 2; // djb2 full-width fold keeps upper-byte-distinct keys separate
    Check(djb2.ContainsKey("Ł") && djb2.Count == 2,
        "CelerityDictionary<string, StringDjb2Hasher>");

    var djb2a = new CelerityDictionary<string, int, StringDjb2AHasher>();
    djb2a["A"] = 1;
    djb2a["Ł"] = 2; // djb2a full-width fold keeps upper-byte-distinct keys separate
    Check(djb2a.ContainsKey("Ł") && djb2a.Count == 2,
        "CelerityDictionary<string, StringDjb2AHasher>");

    var sdbm = new CelerityDictionary<string, int, StringSdbmHasher>();
    sdbm["A"] = 1;
    sdbm["Ł"] = 2; // sdbm full-width fold keeps upper-byte-distinct keys separate
    Check(sdbm.ContainsKey("Ł") && sdbm.Count == 2,
        "CelerityDictionary<string, StringSdbmHasher>");

    var elf = new CelerityDictionary<string, int, StringElfHasher>();
    elf["A"] = 1;
    elf["Ł"] = 2; // ELF full-width fold keeps upper-byte-distinct keys separate
    Check(elf.ContainsKey("Ł") && elf.Count == 2,
        "CelerityDictionary<string, StringElfHasher>");

    var crc32 = new CelerityDictionary<string, int, StringCrc32Hasher>();
    crc32["A"] = 1;
    crc32["Ł"] = 2; // CRC-32 full-width fold keeps upper-byte-distinct keys separate
    Check(crc32.ContainsKey("Ł") && crc32.Count == 2,
        "CelerityDictionary<string, StringCrc32Hasher>");

    var adler32 = new CelerityDictionary<string, int, StringAdler32Hasher>();
    adler32["A"] = 1;
    adler32["Ł"] = 2; // Adler-32 full-width fold keeps upper-byte-distinct keys separate
    Check(adler32.ContainsKey("Ł") && adler32.Count == 2,
        "CelerityDictionary<string, StringAdler32Hasher>");

    var murmur2 = new CelerityDictionary<string, int, StringMurmur2Hasher>();
    murmur2["A"] = 1;
    murmur2["Ł"] = 2; // MurmurHash2 full-width fold keeps upper-byte-distinct keys separate
    Check(murmur2.ContainsKey("Ł") && murmur2.Count == 2,
        "CelerityDictionary<string, StringMurmur2Hasher>");

    var xxh32 = new CelerityDictionary<string, int, StringXxHash32Hasher>();
    xxh32["A"] = 1;
    xxh32["Ł"] = 2; // xxHash32 full-width fold keeps upper-byte-distinct keys separate
    Check(xxh32.ContainsKey("Ł") && xxh32.Count == 2,
        "CelerityDictionary<string, StringXxHash32Hasher>");

    var xxh64 = new CelerityDictionary<string, int, StringXxHash64Hasher>();
    xxh64["A"] = 1;
    xxh64["Ł"] = 2; // xxHash64 full-width fold keeps upper-byte-distinct keys separate
    Check(xxh64.ContainsKey("Ł") && xxh64.Count == 2,
        "CelerityDictionary<string, StringXxHash64Hasher>");

    var metro64 = new CelerityDictionary<string, int, StringMetroHash64Hasher>();
    metro64["A"] = 1;
    metro64["Ł"] = 2; // MetroHash64 full-width fold keeps upper-byte-distinct keys separate
    Check(metro64.ContainsKey("Ł") && metro64.Count == 2,
        "CelerityDictionary<string, StringMetroHash64Hasher>");

    var city64 = new CelerityDictionary<string, int, StringCityHash64Hasher>();
    city64["A"] = 1;
    city64["Ł"] = 2; // CityHash64 full-width fold keeps upper-byte-distinct keys separate
    Check(city64.ContainsKey("Ł") && city64.Count == 2,
        "CelerityDictionary<string, StringCityHash64Hasher>");

    var sip13 = new CelerityDictionary<string, int, StringSipHash13Hasher>();
    sip13["A"] = 1;
    sip13["Ł"] = 2; // SipHash-1-3 full-width fold keeps upper-byte-distinct keys separate
    Check(sip13.ContainsKey("Ł") && sip13.Count == 2,
        "CelerityDictionary<string, StringSipHash13Hasher>");

    var sip24 = new CelerityDictionary<string, int, StringSipHash24Hasher>();
    sip24["A"] = 1;
    sip24["Ł"] = 2; // SipHash-2-4 full-width fold keeps upper-byte-distinct keys separate
    Check(sip24.ContainsKey("Ł") && sip24.Count == 2,
        "CelerityDictionary<string, StringSipHash24Hasher>");

    var halfSip24 = new CelerityDictionary<string, int, StringHalfSipHash24Hasher>();
    halfSip24["A"] = 1;
    halfSip24["Ł"] = 2; // HalfSipHash-2-4 full-width fold keeps upper-byte-distinct keys separate
    Check(halfSip24.ContainsKey("Ł") && halfSip24.Count == 2,
        "CelerityDictionary<string, StringHalfSipHash24Hasher>");

    var highway64 = new CelerityDictionary<string, int, StringHighwayHash64Hasher>();
    highway64["A"] = 1;
    highway64["Ł"] = 2; // HighwayHash64 full-width fold keeps upper-byte-distinct keys separate
    Check(highway64.ContainsKey("Ł") && highway64.Count == 2,
        "CelerityDictionary<string, StringHighwayHash64Hasher>");

    var xxh3 = new CelerityDictionary<string, int, StringXxHash3Hasher>();
    xxh3["A"] = 1;
    xxh3["Ł"] = 2; // XXH3 full-width fold keeps upper-byte-distinct keys separate
    Check(xxh3.ContainsKey("Ł") && xxh3.Count == 2,
        "CelerityDictionary<string, StringXxHash3Hasher>");

    // DefaultHasher<T> routes through EqualityComparer<T>.Default — the most
    // AOT-sensitive path in the library.
    var def = new CelerityDictionary<int, int, DefaultHasher<int>>();
    def[5] = 50;
    Check(def[5] == 50, "CelerityDictionary<int, DefaultHasher<int>>");

    var u32 = new CelerityDictionary<uint, int, UInt32WangNaiveHasher>();
    u32[3000000000u] = 1;
    Check(u32.ContainsKey(3000000000u), "CelerityDictionary<uint, UInt32WangNaiveHasher>");

    var u32w = new CelerityDictionary<uint, int, UInt32WangHasher>();
    u32w[3000000000u] = 1;
    Check(u32w.ContainsKey(3000000000u), "CelerityDictionary<uint, UInt32WangHasher>");

    var u32m = new CelerityDictionary<uint, int, UInt32Murmur3Hasher>();
    u32m[3000000000u] = 1;
    Check(u32m.ContainsKey(3000000000u), "CelerityDictionary<uint, UInt32Murmur3Hasher>");

    var u64 = new CelerityDictionary<ulong, int, UInt64Murmur3Hasher>();
    u64[ulong.MaxValue] = 1;
    Check(u64.ContainsKey(ulong.MaxValue), "CelerityDictionary<ulong, UInt64Murmur3Hasher>");

    var u64w = new CelerityDictionary<ulong, int, UInt64WangHasher>();
    u64w[ulong.MaxValue] = 1;
    Check(u64w.ContainsKey(ulong.MaxValue), "CelerityDictionary<ulong, UInt64WangHasher>");

    var u64wn = new CelerityDictionary<ulong, int, UInt64WangNaiveHasher>();
    u64wn[ulong.MaxValue] = 1;
    Check(u64wn.ContainsKey(ulong.MaxValue), "CelerityDictionary<ulong, UInt64WangNaiveHasher>");

    var murmurInt = new CelerityDictionary<int, int, Int32Murmur3Hasher>();
    murmurInt[1] = 1;
    Check(murmurInt.ContainsKey(1), "CelerityDictionary<int, Int32Murmur3Hasher>");

    // Identity hashers — the zero-work floor. Exercise the out-of-band zero-key
    // slot (Hash(0) == 0 == EmptyKey) plus a dense sequential fill, the shape
    // identity is designed for.
    var identInt = new IntDictionary<string, Int32IdentityHasher>();
    identInt[0] = "zero";
    identInt[1] = "one";
    identInt[-1] = "neg-one";
    Check(identInt[0] == "zero" && identInt[1] == "one" && identInt[-1] == "neg-one"
        && !identInt.ContainsKey(999), "IntDictionary<string, Int32IdentityHasher>");

    var identIntSet = new IntSet<Int32IdentityHasher>();
    for (int i = 0; i < 256; i++) identIntSet.Add(i);
    Check(identIntSet.Count == 256 && identIntSet.Contains(0) && identIntSet.Contains(255)
        && !identIntSet.Contains(256), "IntSet<Int32IdentityHasher>");

    var identLong = new LongDictionary<string, Int64IdentityHasher>();
    identLong[0L] = "zero";
    identLong[1L] = "one";
    identLong[-1L] = "neg-one";
    Check(identLong[0L] == "zero" && identLong[1L] == "one" && identLong[-1L] == "neg-one"
        && !identLong.ContainsKey(999L), "LongDictionary<string, Int64IdentityHasher>");

    var identLongSet = new LongSet<Int64IdentityHasher>();
    for (long i = 0; i < 256; i++) identLongSet.Add(i);
    Check(identLongSet.Count == 256 && identLongSet.Contains(0L) && identLongSet.Contains(255L)
        && !identLongSet.Contains(256L), "LongSet<Int64IdentityHasher>");

    var identUInt = new CelerityDictionary<uint, string, UInt32IdentityHasher>();
    identUInt[0u] = "zero";
    identUInt[1u] = "one";
    identUInt[uint.MaxValue] = "max";
    Check(identUInt[0u] == "zero" && identUInt[1u] == "one" && identUInt[uint.MaxValue] == "max"
        && !identUInt.ContainsKey(999u), "CelerityDictionary<uint, UInt32IdentityHasher>");

    var identULongSet = new CeleritySet<ulong, UInt64IdentityHasher>();
    for (ulong i = 0; i < 256; i++) identULongSet.Add(i);
    Check(identULongSet.Count == 256 && identULongSet.Contains(0UL) && identULongSet.Contains(255UL)
        && !identULongSet.Contains(256UL), "CeleritySet<ulong, UInt64IdentityHasher>");

    var wangInt = new CelerityDictionary<int, int, Int32WangHasher>();
    wangInt[1] = 1;
    Check(wangInt.ContainsKey(1), "CelerityDictionary<int, Int32WangHasher>");

    var wangLong = new CelerityDictionary<long, int, Int64WangHasher>();
    wangLong[1L] = 1;
    Check(wangLong.ContainsKey(1L), "CelerityDictionary<long, Int64WangHasher>");

    var murmurLong = new CelerityDictionary<long, int, Int64Murmur3Hasher>();
    murmurLong[1L] = 1;
    Check(murmurLong.ContainsKey(1L), "CelerityDictionary<long, Int64Murmur3Hasher>");
}

// PooledCelerityDictionary — ArrayPool-backed, disposable dictionary. Exercise the
// full surface plus the rent/return lifecycle (Dispose) so the AOT publish compiles
// the new generic instantiations and the ArrayPool<T?> code paths.
{
    using (var pooled = new PooledCelerityDictionary<int, int, Int32WangNaiveHasher>())
    {
        pooled[42] = 1;
        pooled[42]++;
        pooled[0] = 99; // out-of-band default key
        Check(pooled.TryAdd(7, 100), "PooledCelerityDictionary.TryAdd new key");
        Check(!pooled.TryAdd(7, 999), "PooledCelerityDictionary.TryAdd duplicate");
        Check(pooled[42] == 2 && pooled[0] == 99, "PooledCelerityDictionary round-trip");
        Check(pooled.Remove(7), "PooledCelerityDictionary.Remove");
        var sum = 0;
        foreach (var kvp in pooled) sum += kvp.Value;
        Check(sum == 2 + 99, "PooledCelerityDictionary enumeration");
        Check(pooled.Count == 2, "PooledCelerityDictionary count");
    }

    // Reference-type key/value instantiation exercises the clear-on-return path.
    using var pooledStr = new PooledCelerityDictionary<string, string, StringFnV1AHasher>();
    pooledStr[null!] = "null-key"; // out-of-band null key
    pooledStr["a"] = "alpha";
    Check(pooledStr[null!] == "null-key" && pooledStr["a"] == "alpha",
        "PooledCelerityDictionary<string, string> null-key + round-trip");
}

// PooledCeleritySet — the set-shaped sibling of the dictionary above. It shares the rent/return
// lifecycle but is a separate closed generic, so nothing the dictionary rooted covers it: ILC has to
// emit its probe, its Dispose and — for a reference-typed element — the clear-on-return arm of the
// RuntimeHelpers.IsReferenceOrContainsReferences guard, which is a compile-time constant per
// instantiation rather than a runtime branch. Exercise the full surface plus the lifecycle.
{
    using (var pooled = new PooledCeleritySet<int, Int32WangNaiveHasher>())
    {
        pooled.Add(1);
        Check(pooled.TryAdd(2), "PooledCeleritySet.TryAdd new");
        Check(!pooled.TryAdd(1), "PooledCeleritySet.TryAdd duplicate");
        pooled.Add(0); // zero element stored out-of-band, never hashed
        Check(pooled.Contains(0) && pooled.Contains(1), "PooledCeleritySet.Contains");
        Check(pooled.Remove(2) && !pooled.Contains(2), "PooledCeleritySet.Remove");
        var count = 0;
        foreach (var _ in pooled) count++;
        Check(count == pooled.Count && pooled.Count == 2, "PooledCeleritySet enumeration/count");

        // EnsureCapacity rents a larger buffer and returns the old one mid-life.
        Check(pooled.EnsureCapacity(512) >= 512 && pooled.Contains(1), "PooledCeleritySet.EnsureCapacity");
        pooled.TrimExcess();
        Check(pooled.Count == 2 && pooled.Contains(0), "PooledCeleritySet.TrimExcess");
    }

    // Reference-typed element instantiation: this is the one whose rented arrays are cleared on return.
    using var words = new PooledCeleritySet<string, StringFnV1AHasher>(new[] { "alice", "bob", "alice" });
    words.Add(null!); // null element stored out-of-band, so the hasher is never called with null
    Check(words.Count == 3 && words.Contains(null!) && words.Contains("alice"),
        "PooledCeleritySet<string> IEnumerable ctor + null element");
    Check(((IReadOnlySet<string>)words).SetEquals(new[] { "alice", "bob", null! }),
        "PooledCeleritySet IReadOnlySet<T>");
}

// Sets — IntSet, LongSet, CeleritySet.
{
    var s = new IntSet();
    s.Add(1);
    Check(s.TryAdd(2), "IntSet.TryAdd new");
    Check(!s.TryAdd(1), "IntSet.TryAdd duplicate");
    s.Add(0); // zero element out-of-band
    Check(s.Contains(0) && s.Contains(1), "IntSet.Contains");
    Check(s.Remove(2), "IntSet.Remove");
    var count = 0;
    foreach (var _ in s) count++;
    Check(count == s.Count && s.Count == 2, "IntSet enumeration/count");

    var ls = new LongSet();
    ls.Add(1L << 40);
    ls.Add(1L);
    Check(ls.Count == 2 && ls.Contains(1L << 40), "LongSet upper-bits distinctness");

    var gs = new CeleritySet<Guid, GuidHasher>();
    var g = Guid.NewGuid();
    gs.Add(g);
    gs.Add(Guid.Empty);
    Check(gs.Contains(g) && gs.Contains(Guid.Empty), "CeleritySet<Guid>");

    // The read-only interface is declared alongside ISet<T> and satisfied by the same public
    // members; reaching the queries through it pins that dispatch survives trimming on a
    // hasher-parameterized generic.
    IReadOnlySet<int> ro = s;
    Check(ro.Count == 2 && ro.Contains(0) && ro.IsSubsetOf(new[] { 0, 1, 9 }) && !ro.Overlaps(new[] { 7 }),
        "IntSet IReadOnlySet<int>");
    Check(((IReadOnlySet<Guid>)gs).SetEquals(new[] { g, Guid.Empty }), "CeleritySet IReadOnlySet<T>");
}

// RobinHoodSet — probe-distance-ordered open addressing with backward-shift deletion. The only one of
// the specialized sets whose dictionary sibling has no section of its own (RobinHoodDictionary is
// reached through the IDictionary<,> drive near the end of this file), so nothing else here roots the
// displacement swap or the shift-back. Exercise the surface plus a fill long enough to make both run.
{
    var s = new RobinHoodSet<int, Int32WangNaiveHasher>();
    s.Add(1);
    Check(s.TryAdd(2), "RobinHoodSet.TryAdd new");
    Check(!s.TryAdd(1), "RobinHoodSet.TryAdd duplicate");
    s.Add(0); // zero element stored out-of-band, never hashed
    Check(s.Contains(0) && s.Contains(1), "RobinHoodSet.Contains");
    Check(s.Remove(2) && !s.Contains(2), "RobinHoodSet.Remove (backward-shift)");
    var count = 0;
    foreach (var _ in s) count++;
    Check(count == s.Count && s.Count == 2, "RobinHoodSet enumeration/count");

    // Force resizes and long probe runs, then delete half so the shift-back compacts real clusters.
    var grow = new RobinHoodSet<int, Int32WangNaiveHasher>(capacity: 16);
    for (int i = 1; i <= 500; i++) grow.Add(i);
    bool ok = true;
    for (int i = 1; i <= 500; i++) ok &= grow.Contains(i);
    for (int i = 1; i <= 500; i += 2) ok &= grow.Remove(i);
    for (int i = 2; i <= 500; i += 2) ok &= grow.Contains(i);
    Check(ok && grow.Count == 250, "RobinHoodSet resize + backward-shift round-trip");

    var words = new RobinHoodSet<string, StringMurmur3Hasher>(new[] { "alice", "bob", "alice" });
    words.Add(null!); // null element stored out-of-band
    Check(words.Count == 3 && words.Contains(null!) && words.Contains("alice"),
        "RobinHoodSet<string> IEnumerable ctor + null element");
    Check(((IReadOnlySet<string>)words).IsSupersetOf(new[] { "alice", "bob" }), "RobinHoodSet IReadOnlySet<T>");

    var byGuid = new RobinHoodSet<Guid, GuidHasher>();
    var gid = Guid.NewGuid();
    byGuid.Add(gid);
    byGuid.Add(Guid.Empty); // out-of-band default-element slot
    Check(byGuid.Contains(gid) && byGuid.Contains(Guid.Empty), "RobinHoodSet<Guid> round-trip + empty-guid slot");
}

// IEnumerable constructors (collection-count sizing path).
{
    var source = new Dictionary<int, int> { [1] = 1, [2] = 2, [3] = 3 };
    var d = new IntDictionary<int>(source);
    Check(d.Count == 3, "IntDictionary IEnumerable ctor");

    var setSource = new[] { 1, 2, 2, 3 };
    var set = new IntSet(setSource);
    Check(set.Count == 3, "IntSet IEnumerable ctor dedupe");
}

// FrozenCelerityDictionary — build-once perfect-hash dictionary (default and
// custom-hasher generic instantiations), the out-of-band null key, and the
// base-hash-collision fallback path ('A' / 'Ł' under the low-byte FNV-1a hasher).
{
    var frozen = new FrozenCelerityDictionary<int>(new[]
    {
        new KeyValuePair<string, int>("alice", 1),
        new KeyValuePair<string, int>("bob", 2),
        new KeyValuePair<string, int>(null!, 99),
    });
    Check(frozen.Count == 3 && frozen["alice"] == 1 && frozen[null!] == 99,
        "FrozenCelerityDictionary<int> build + null key");

    var frozenMurmur = new FrozenCelerityDictionary<int, StringMurmur3Hasher>(new[]
    {
        new KeyValuePair<string, int>("x", 10),
        new KeyValuePair<string, int>("y", 20),
    });
    Check(frozenMurmur["y"] == 20 && !frozenMurmur.ContainsKey("z"),
        "FrozenCelerityDictionary<int, StringMurmur3Hasher>");

    var frozenFallback = new FrozenCelerityDictionary<int, StringFnV1AHasher>(new[]
    {
        new KeyValuePair<string, int>("A", 1),
        new KeyValuePair<string, int>("Ł", 2),
    });
    Check(frozenFallback["A"] == 1 && frozenFallback["Ł"] == 2,
        "FrozenCelerityDictionary fallback keeps base-hash-colliding keys distinct");
}

// FrozenCeleritySet — build-once perfect-hash set (default and custom-hasher
// generic instantiations), the out-of-band null element, the IReadOnlySet surface,
// and the base-hash-collision fallback path ('A' / 'Ł' under the low-byte FNV-1a).
{
    var frozen = new FrozenCeleritySet(new[] { "alice", "bob", null! });
    Check(frozen.Count == 3 && frozen.Contains("alice") && frozen.Contains(null!),
        "FrozenCeleritySet build + null element");
    Check(frozen.IsSupersetOf(new[] { "alice" }) && frozen.Overlaps(new[] { "bob", "z" }),
        "FrozenCeleritySet IReadOnlySet surface");

    var frozenMurmur = new FrozenCeleritySet<StringMurmur3Hasher>(new[] { "x", "y" });
    Check(frozenMurmur.Contains("y") && !frozenMurmur.Contains("z"),
        "FrozenCeleritySet<StringMurmur3Hasher>");

    var frozenFallbackSet = new FrozenCeleritySet<StringFnV1AHasher>(new[] { "A", "Ł" });
    Check(frozenFallbackSet.Contains("A") && frozenFallbackSet.Contains("Ł") && frozenFallbackSet.Count == 2,
        "FrozenCeleritySet fallback keeps base-hash-colliding elements distinct");
}

// CelerityMultiMap — one-to-many map (default and custom-hasher generic
// instantiations), grouping Adds, the out-of-band default-key group, the two
// removal shapes, and the ILookup<,> surface.
{
    var multi = new CelerityMultiMap<string, int, StringFnV1AHasher>();
    multi.Add("a", 1);
    multi.Add("a", 2);
    multi.Add("b", 3);
    multi.Add(null!, 99); // out-of-band default-key group
    Check(multi.Count == 3 && multi.ValueCount == 4, "CelerityMultiMap counts");
    Check(multi["a"].Count == 2 && multi[null!][0] == 99, "CelerityMultiMap group + null key");
    Check(multi.Remove("a", 1) && multi["a"].Count == 1, "CelerityMultiMap.Remove single value");
    Check(multi.RemoveAll("b") && !multi.ContainsKey("b"), "CelerityMultiMap.RemoveAll");

    System.Linq.ILookup<string, int> lookup = multi;
    Check(lookup.Contains("a") && System.Linq.Enumerable.Count(lookup["a"]) == 1,
        "CelerityMultiMap ILookup surface");

    var multiGuid = new CelerityMultiMap<System.Guid, int, GuidHasher>();
    multiGuid.Add(System.Guid.Empty, 7);
    Check(multiGuid[System.Guid.Empty][0] == 7, "CelerityMultiMap<Guid, int, GuidHasher>");
}

// CelerityMultiSet — counting multiset (element -> multiplicity): counting Adds,
// the out-of-band default/null element, the two removal shapes, SetCount, and the
// (element, count) enumeration.
{
    var bag = new CelerityMultiSet<string, StringFnV1AHasher>();
    bag.Add("a");
    bag.Add("a");
    bag.Add("b", 3);
    bag.Add(null!, 2); // out-of-band default element
    Check(bag.Count == 3 && bag.TotalCount == 7, "CelerityMultiSet counts");
    Check(bag["a"] == 2 && bag[null!] == 2, "CelerityMultiSet multiplicity + null element");
    Check(bag.Remove("a") && bag["a"] == 1, "CelerityMultiSet.Remove decrements");
    Check(bag.RemoveAll("b") && !bag.Contains("b"), "CelerityMultiSet.RemoveAll");
    Check(bag.SetCount("c", 5) == 0 && bag["c"] == 5, "CelerityMultiSet.SetCount creates");
    Check(bag.SetCount("c", 0) == 5 && !bag.Contains("c"), "CelerityMultiSet.SetCount removes");

    int distinct = 0;
    foreach (var pair in bag) distinct += pair.Value > 0 ? 1 : 0;
    Check(distinct == bag.Count, "CelerityMultiSet enumeration");

    var bagFromSeq = new CelerityMultiSet<int, Int32WangNaiveHasher>(new[] { 1, 1, 2 });
    Check(bagFromSeq[1] == 2 && bagFromSeq[2] == 1, "CelerityMultiSet IEnumerable<T> counting ctor");
}

// LruCache — fixed-capacity least-recently-used cache. Exercise put/get, the
// recency-preserving eviction, a promoting read sparing an entry, peek/remove, the
// out-of-band default/zero key, and the MRU->LRU struct enumerator.
{
    var cache = new LruCache<int, string, Int32WangNaiveHasher>(3);
    cache[0] = "zero"; // out-of-band default key
    cache[1] = "one";
    cache[2] = "two";
    Check(cache.Count == 3 && cache[0] == "zero", "LruCache put/get + default key");

    _ = cache[0];      // promote 0 -> MRU..LRU = 0, 2, 1
    cache[3] = "three"; // evicts the least-recently-used (1), not 0
    Check(!cache.ContainsKey(1) && cache.ContainsKey(0), "LruCache evicts LRU, spares read");

    Check(cache.TryPeek(0, out string? peeked) && peeked == "zero", "LruCache TryPeek");
    Check(cache.TryPeekLeastRecentlyUsed(out int lruKey, out _) && lruKey == 2, "LruCache peek LRU");
    Check(cache.Remove(2, out string? removed) && removed == "two", "LruCache Remove out value");

    var order = new List<int>();
    foreach (var kvp in cache) order.Add(kvp.Key);
    Check(order.Count == 2 && order[0] == 3, "LruCache MRU-first enumeration");

    var seeded = new LruCache<int, int, Int32WangNaiveHasher>(2,
        new[] { new KeyValuePair<int, int>(1, 10), new KeyValuePair<int, int>(2, 20), new KeyValuePair<int, int>(3, 30) });
    Check(seeded.Count == 2 && !seeded.ContainsKey(1) && seeded.ContainsKey(3), "LruCache source ctor evicts oldest");
}

// LfuCache — fixed-capacity least-frequently-used cache. Exercise put/get, the frequency
// accounting, frequency-ordered eviction with the least-recently-used tie-break, the
// scan-resistance the type exists for, peek/remove, the out-of-band default/zero key, and the
// most-frequently-used-first struct enumerator.
{
    var cache = new LfuCache<int, string, Int32WangNaiveHasher>(3);
    cache[0] = "zero"; // out-of-band default key
    cache[1] = "one";
    cache[2] = "two";
    Check(cache.Count == 3 && cache[0] == "zero", "LfuCache put/get + default key");

    // The indexer get above already counted as a use, so 0 sits at frequency 2 while 1 and 2 are
    // still at 1. Inserting a fourth key evicts 1 — the oldest of the two singletons — not 0.
    Check(cache.TryGetFrequency(0, out long zeroUses) && zeroUses == 2, "LfuCache TryGetFrequency");
    cache[3] = "three";
    Check(!cache.ContainsKey(1) && cache.ContainsKey(0), "LfuCache evicts LFU, spares read");

    Check(cache.TryPeek(0, out string? peeked) && peeked == "zero", "LfuCache TryPeek");
    // Surviving: 0 at frequency 2, then 2 and 3 at frequency 1 with 2 the older of them.
    Check(cache.TryPeekLeastFrequentlyUsed(out int lfuKey, out _) && lfuKey == 2, "LfuCache peek LFU");
    Check(cache.TryPeekMostFrequentlyUsed(out int mfuKey, out _) && mfuKey == 0, "LfuCache peek MFU");
    Check(cache.Remove(2, out string? removed) && removed == "two", "LfuCache Remove out value");

    // 0 (frequency 2) leads 3 (frequency 1).
    var order = new List<int>();
    foreach (var kvp in cache) order.Add(kvp.Key);
    Check(order.Count == 2 && order[0] == 0 && order[1] == 3, "LfuCache MFU-first enumeration");

    // The property the type exists for: a scan the length of the cache must not evict the hot key.
    var scan = new LfuCache<int, int, Int32WangNaiveHasher>(4);
    scan[100] = 1;
    for (int i = 0; i < 5; i++) _ = scan[100];   // 100 reaches frequency 6
    for (int k = 0; k < 12; k++) scan[k] = k;    // a stream of one-shot keys, 3x the capacity
    Check(scan.ContainsKey(100), "LfuCache hot key survives a scan");
}

// SieveCache — fixed-capacity cache with SIEVE eviction. Exercise put/get, that a hit marks an
// entry visited instead of reordering it (so it survives one sweep and enumeration order is
// unchanged), the hand resuming where it stopped, peek/remove, the out-of-band default/zero key,
// and the newest-first struct enumerator.
{
    var cache = new SieveCache<int, string, Int32WangNaiveHasher>(3);
    cache[0] = "zero"; // out-of-band default key
    cache[1] = "one";
    cache[2] = "two";
    Check(cache.Count == 3 && cache[0] == "zero", "SieveCache put/get + default key");

    // The indexer get above marked 0 visited. Inserting a fourth key sweeps from the oldest entry:
    // the hand clears 0's bit and evicts 1, the first unvisited entry it reaches.
    cache[3] = "three";
    Check(!cache.ContainsKey(1) && cache.ContainsKey(0), "SieveCache evicts unvisited, spares read");

    var order = new List<int>();
    foreach (var kvp in cache) order.Add(kvp.Key);
    Check(order.Count == 3 && order[0] == 3 && order[1] == 2 && order[2] == 0, "SieveCache newest-first enumeration");

    // The hand rests on 2, so the next insert evicts 2, not 0 (whose bit is clear but which the hand
    // has already passed).
    Check(cache.TryPeek(0, out string? peeked) && peeked == "zero", "SieveCache TryPeek");
    cache[4] = "four";
    Check(!cache.ContainsKey(2) && cache.ContainsKey(0), "SieveCache hand resumes where it stopped");
    Check(cache.Remove(0, out string? removed) && removed == "zero", "SieveCache Remove out value");

    // A hit during enumeration is not a structural change.
    int seen = 0;
    foreach (var kvp in cache) { _ = cache[kvp.Key]; seen++; }
    Check(seen == 2, "SieveCache hit keeps enumerator valid");
}

// TinyLfuCache — fixed-capacity cache with W-TinyLFU admission. Exercise put/get, the out-of-band
// default/zero key, the frequency sketch (estimates for resident and evicted keys), admission on a
// strict win and rejection on a tie, the window-probation-protected struct enumerator, peek/remove,
// and Clear forgetting every frequency.
{
    // Capacity 2: a one-entry window over a one-entry main region.
    var cache = new TinyLfuCache<int, string, Int32WangNaiveHasher>(2);
    cache[0] = "zero"; // out-of-band default key
    cache[1] = "one";  // 0 overflows the window into probation
    Check(cache.Count == 2 && cache[0] == "zero", "TinyLfuCache put/get + default key");
    Check(cache.GetFrequencyEstimate(0) == 2 && cache.GetFrequencyEstimate(1) == 1, "TinyLfuCache frequency estimates");

    // The full cache compares candidate 1 (one use) with victim 0 (two): a tie or loss evicts the candidate.
    cache[2] = "two";
    Check(cache.ContainsKey(0) && !cache.ContainsKey(1) && cache.ContainsKey(2), "TinyLfuCache rejects the colder candidate");
    Check(cache.GetFrequencyEstimate(1) == 1, "TinyLfuCache remembers an evicted key");

    _ = cache[2];
    _ = cache[2];
    cache[3] = "three"; // candidate 2 (three uses) beats victim 0 (two)
    Check(!cache.ContainsKey(0) && cache.ContainsKey(2), "TinyLfuCache admits the hotter candidate");

    var order = new List<int>();
    foreach (var kvp in cache) order.Add(kvp.Key);
    Check(order.Count == 2 && order[0] == 3 && order[1] == 2, "TinyLfuCache window-then-main enumeration");

    Check(cache.TryPeek(2, out string? peeked) && peeked == "two", "TinyLfuCache TryPeek");
    Check(cache.Remove(2, out string? removed) && removed == "two", "TinyLfuCache Remove out value");
    cache.Clear();
    Check(cache.Count == 0 && cache.GetFrequencyEstimate(2) == 0, "TinyLfuCache Clear forgets frequencies");
}

// TtlCache — fixed-capacity cache whose entries expire. Exercise put/get on a manual clock, expiry,
// a per-write time-to-live that lands out of write order (the heap path), eviction of the entry closest
// to expiry, the time left, the purge a write runs, RemoveExpired, the struct enumerator, and the
// system-clock constructor that reads Stopwatch directly.
{
    var clock = new AotManualClock();
    var cache = new TtlCache<int, string, Int32WangNaiveHasher>(3, TimeSpan.FromTicks(10), clock);
    cache[0] = "zero"; // default key
    cache[1] = "one";
    cache.AddOrUpdate(2, "two", TimeSpan.FromTicks(4)); // expires before 0 and 1
    Check(cache.Count == 3 && cache[0] == "zero" && cache[2] == "two", "TtlCache put/get + default key");
    Check(cache.TryGetTimeToLive(2, out TimeSpan left) && left == TimeSpan.FromTicks(4), "TtlCache time left");

    cache[3] = "three"; // full: evicts 2, the earliest expiry, not 0, the oldest write
    Check(!cache.ContainsKey(2) && cache.ContainsKey(0) && cache.ContainsKey(3), "TtlCache evicts the earliest expiry");

    clock.Now = 10;
    Check(!cache.TryGet(0, out _) && cache.Count == 3, "TtlCache reads expire without mutating");
    cache.AddOrUpdate(4, "four", Timeout.InfiniteTimeSpan);
    Check(cache.Count == 1 && cache.ContainsKey(4), "TtlCache writes purge expired entries");
    Check(cache.TryGetTimeToLive(4, out left) && left == Timeout.InfiniteTimeSpan, "TtlCache infinite time-to-live");

    cache[5] = "five";
    var keys = new List<int>();
    foreach (var kvp in cache) keys.Add(kvp.Key);
    keys.Sort();
    Check(keys.Count == 2 && keys[0] == 4 && keys[1] == 5, "TtlCache enumeration");

    clock.Now = 20;
    Check(cache.RemoveExpired() == 1 && cache.Remove(4, out string? removed) && removed == "four", "TtlCache RemoveExpired + Remove out value");

    var system = new TtlCache<string, int, StringFnV1AHasher>(4, TimeSpan.FromHours(1));
    system["a"] = 1;
    Check(system.TryGet("a", out int a) && a == 1 && system.TimeProvider == TimeProvider.System, "TtlCache system clock");
}

// Deque — growable double-ended queue over a circular buffer. Exercise both-ends push/pop,
// the front-relative indexer, wrap-around growth, Try* peeks, the front-to-back struct
// enumerator, and the IEnumerable constructor.
{
    var dq = new Deque<int>(new[] { 1, 2, 3 }); // front-to-back: 1, 2, 3
    dq.PushFront(0);  // [0, 1, 2, 3]
    dq.PushBack(4);   // [0, 1, 2, 3, 4]
    Check(dq.Count == 5 && dq[0] == 0 && dq[4] == 4, "Deque push both ends + indexer");
    Check(dq.PopFront() == 0 && dq.PopBack() == 4, "Deque pop both ends");
    Check(dq.PeekFront() == 1 && dq.PeekBack() == 3, "Deque peek both ends");

    // Force wrap-around and growth over a small buffer.
    var churn = new Deque<int>(4);
    for (int i = 0; i < 100; i++) churn.PushBack(i);
    for (int i = 0; i < 50; i++) Check(churn.PopFront() == i, "Deque wrap-around FIFO churn");
    Check(churn.Count == 50 && churn[0] == 50, "Deque count after churn");

    Check(churn.TryPeekFront(out int f) && f == 50, "Deque TryPeekFront");
    var empty = new Deque<int>();
    Check(!empty.TryPopBack(out _), "Deque TryPopBack on empty");

    var order = new List<int>();
    var seq = new Deque<int>();
    seq.PushBack(2); seq.PushFront(1); seq.PushBack(3);
    foreach (int x in seq) order.Add(x);
    Check(order.Count == 3 && order[0] == 1 && order[2] == 3, "Deque front-to-back enumeration");
}

// BTreeList — positional list over a counted B+ tree. Exercise the bottom-up bulk constructor and an
// Add-built list deep enough for a third level (more than 64 leaves of 128), the count-subtracting indexer
// descent, Insert / RemoveAt at the front, middle and back (splits, borrows, merges and the root collapse on
// the way down), the linear IndexOf / Remove, CopyTo, and the leaf-chain struct enumerator — including the
// in-place set that, unlike List<T>'s, does not invalidate it.
{
    var bulk = new BTreeList<int>(Enumerable.Range(0, 10_000));
    Check(bulk.Count == 10_000 && bulk.Depth == 3 && bulk[0] == 0 && bulk[6_789] == 6_789 && bulk[^1] == 9_999,
        "BTreeList bulk constructor + indexer");

    var list = new BTreeList<int>();
    for (int i = 0; i < 10_000; i++) list.Add(i);
    Check(list.Depth == 3 && list[5_000] == 5_000, "BTreeList Add-built three levels");

    list.Insert(0, -1);
    list.Insert(5_001, -2);
    list.Insert(list.Count, -3);
    Check(list.Count == 10_003 && list[0] == -1 && list[5_001] == -2 && list[^1] == -3 && list[5_002] == 5_000,
        "BTreeList Insert front, middle and back");

    list.RemoveAt(5_001);
    list.RemoveAt(0);
    Check(list.Remove(-3) && !list.Remove(-3) && list.IndexOf(4_321) == 4_321 && list.Contains(9_999),
        "BTreeList RemoveAt / Remove / IndexOf");

    // Below 64 elements no tree can be two levels deep (a root over two leaves at least a quarter full).
    while (list.Count > 60) list.RemoveAt(list.Count / 2);
    Check(list.Count == 60 && list.Depth == 1 && list[0] == 0 && list[^1] == 9_999, "BTreeList drain collapses the root");

    var copy = new int[62];
    list.CopyTo(copy, 1);
    Check(copy[0] == 0 && copy[1] == 0 && copy[60] == 9_999 && copy[61] == 0, "BTreeList CopyTo");

    long sum = 0;
    foreach (int x in bulk) sum += x;
    Check(sum == 49_995_000 && bulk.ToArray().Length == 10_000, "BTreeList leaf-chain enumeration");

    var enumerator = bulk.GetEnumerator();
    bulk[0] = 42;
    Check(enumerator.MoveNext() && enumerator.Current == 42, "BTreeList set keeps an enumerator valid");
    bulk.Add(10_000);
    bool threw = false;
    try { enumerator.MoveNext(); } catch (InvalidOperationException) { threw = true; }
    Check(threw, "BTreeList Add invalidates an enumerator");

    bulk.Clear();
    Check(bulk.Count == 0 && bulk.Depth == 1 && !bulk.Contains(0), "BTreeList Clear");
}

// GapBuffer — positional list over one array with a movable gap. Exercise the ICollection and capacity
// constructors, a cursor edit at the gap and a gap move in each direction, the growth that reopens the gap
// at the edit, the branch-free indexer either side of a mid-list gap, a RemoveRange straddling the gap, an
// InsertRange fed a span over the buffer's own storage, GetSpans, EnsureCapacity / TrimExcess keeping the
// gap, CopyTo, and the struct enumerator — including the in-place set that does not invalidate it. A string
// instantiation covers the slot-clearing paths only a reference type compiles in.
{
    var gb = new GapBuffer<int>(Enumerable.Range(0, 1_000).ToArray());
    Check(gb.Count == 1_000 && gb.Capacity == 1_000 && gb.GapPosition == 1_000 && gb[999] == 999,
        "GapBuffer ICollection constructor");

    gb.Insert(500, -1);
    Check(gb.GapPosition == 501 && gb.Capacity == 2_000 && gb[500] == -1 && gb[501] == 500 && gb[499] == 499,
        "GapBuffer growth reopens the gap at the edit");
    gb.Insert(501, -2);
    Check(gb.GapPosition == 502 && gb[501] == -2 && gb[502] == 500, "GapBuffer insert at the gap");
    gb.RemoveAt(100);
    gb.Insert(900, -3);
    Check(gb.GapPosition == 901 && gb[99] == 99 && gb[100] == 101 && gb[900] == -3 && gb[^1] == 999,
        "GapBuffer gap moves left and right");

    gb.RemoveRange(899, 3);
    Check(gb.GapPosition == 899 && gb.Count == 999 && gb[898] == 897 && gb[899] == 900,
        "GapBuffer RemoveRange straddling the gap");

    gb.GetSpans(out ReadOnlySpan<int> beforeGap, out ReadOnlySpan<int> afterGap);
    Check(beforeGap.Length == 899 && afterGap.Length == 100 && beforeGap[0] == 0 && afterGap[^1] == 999,
        "GapBuffer GetSpans");
    gb.InsertRange(0, afterGap.Slice(0, 4));
    Check(gb.Count == 1_003 && gb.GapPosition == 4 && gb[0] == 900 && gb[3] == 903 && gb[4] == 0,
        "GapBuffer InsertRange of its own span");

    Check(gb.IndexOf(-2) == 504 && gb.Remove(-2) && !gb.Contains(-2) && gb.GapPosition == 504,
        "GapBuffer IndexOf / Remove");

    Check(gb.EnsureCapacity(5_000) >= 5_000 && gb.GapPosition == 504, "GapBuffer EnsureCapacity keeps the gap");
    gb.TrimExcess();
    Check(gb.Capacity == gb.Count && gb.GapPosition == 504 && gb[504] == 500, "GapBuffer TrimExcess keeps the gap");

    var copy = new int[gb.Count + 2];
    gb.CopyTo(copy, 1);
    Check(copy[0] == 0 && copy[1] == 900 && copy[^2] == 999 && copy[^1] == 0 && gb.ToArray().Length == gb.Count,
        "GapBuffer CopyTo / ToArray");

    long sum = 0;
    foreach (int x in gb) sum += x;
    long expected = 0;
    for (int i = 0; i < gb.Count; i++) expected += gb[i];
    Check(sum == expected, "GapBuffer struct enumeration");

    var enumerator = gb.GetEnumerator();
    gb[0] = 42;
    Check(enumerator.MoveNext() && enumerator.Current == 42, "GapBuffer set keeps an enumerator valid");
    gb.Insert(10, 7);
    bool threw = false;
    try { enumerator.MoveNext(); } catch (InvalidOperationException) { threw = true; }
    Check(threw, "GapBuffer Insert invalidates an enumerator");

    var text = new GapBuffer<string>(8);
    text.InsertRange(0, new[] { "a", "b", "c", "d", "e" });
    text.RemoveAt(4);
    text.Insert(1, "x");
    text.RemoveRange(2, 2);
    Check(string.Join("", text) == "axd" && text.GapPosition == 2, "GapBuffer<string> cursor edits");
    text.Clear();
    Check(text.Count == 0 && text.GapPosition == 0 && text.Capacity == 8, "GapBuffer<string> Clear");
}

// SegmentedList — growable list in fixed 64 KB segments. Exercise an Add-built list across three segments
// (the first segment's doubling and the hand-off to whole segments), the two-load indexer, Insert / RemoveAt
// carrying an element across every later segment boundary, the AddRange fast paths, GetSegment spans,
// CopyTo / ToArray, Clear keeping capacity and TrimExcess releasing it, and the struct enumerator — including
// the in-place set that, unlike List<T>'s, does not invalidate it. A string instantiation covers the
// per-type segment length (Unsafe.SizeOf<T> in a static initializer) and the reference-clearing path.
{
    var list = new SegmentedList<int>();
    for (int i = 0; i < 40_000; i++) list.Add(i);
    Check(list.SegmentLength == 16_384 && list.SegmentCount == 3 && list.Capacity == 3 * 16_384,
        "SegmentedList Add-built three segments");
    Check(list[0] == 0 && list[16_383] == 16_383 && list[16_384] == 16_384 && list[^1] == 39_999,
        "SegmentedList indexer across segment boundaries");

    list.Insert(1, -1);
    Check(list.Count == 40_001 && list[1] == -1 && list[16_384] == 16_383 && list[32_768] == 32_767 && list[^1] == 39_999,
        "SegmentedList Insert carries across boundaries");
    list.RemoveAt(1);
    Check(list.Count == 40_000 && list[1] == 1 && list[16_384] == 16_384 && list[^1] == 39_999,
        "SegmentedList RemoveAt carries back");
    Check(list.Remove(39_999) && !list.Remove(39_999) && list.IndexOf(20_000) == 20_000 && list.Contains(0),
        "SegmentedList Remove / IndexOf / Contains");

    list.AddRange(new[] { 1, 2 });
    list.AddRange(new List<int> { 3 });
    list.AddRange(new SegmentedList<int>(Enumerable.Range(4, 2)));
    Check(list.Count == 40_004 && list[39_999] == 1 && list[^1] == 5, "SegmentedList AddRange array / List / SegmentedList");

    long spanSum = 0;
    for (int s = 0; s < list.SegmentCount; s++)
        foreach (int x in list.GetSegment(s)) spanSum += x;
    long sum = 0;
    foreach (int x in list) sum += x;
    Check(spanSum == sum && list.GetSegment(0).Length == 16_384 && list.GetSegment(2).Length == 40_004 - 32_768,
        "SegmentedList GetSegment spans match enumeration");

    var copy = new int[40_006];
    list.CopyTo(copy, 1);
    Check(copy[0] == 0 && copy[1] == 0 && copy[16_385] == 16_384 && copy[40_004] == 5 && copy[40_005] == 0
        && list.ToArray().Length == 40_004, "SegmentedList CopyTo / ToArray");

    var enumerator = list.GetEnumerator();
    list[0] = 42;
    Check(enumerator.MoveNext() && enumerator.Current == 42, "SegmentedList set keeps an enumerator valid");
    list.Add(7);
    bool threw = false;
    try { enumerator.MoveNext(); } catch (InvalidOperationException) { threw = true; }
    Check(threw, "SegmentedList Add invalidates an enumerator");

    int capacity = list.Capacity;
    list.Clear();
    Check(list.Count == 0 && list.SegmentCount == 0 && list.Capacity == capacity, "SegmentedList Clear keeps capacity");
    list.TrimExcess();
    Check(list.Capacity == 0, "SegmentedList TrimExcess releases segments");

    var names = new SegmentedList<string>();
    for (int i = 0; i < 9_000; i++) names.Add(i.ToString());
    Check(names.SegmentLength == 64 * 1024 / IntPtr.Size && names.SegmentCount == (IntPtr.Size == 8 ? 2 : 1)
        && names[8_999] == "8999", "SegmentedList<string> segment length");
    names.Clear();
    Check(names.Count == 0 && names.IndexOf("0") == -1, "SegmentedList<string> Clear");
}

// CompressedTimeSeries — append-only Gorilla-compressed (timestamp, double) series with decimal erasure.
// Exercise every delta-of-delta bucket, every value storage mode (unchanged, verbatim, decimal-erased, the
// change between them), block boundaries, the block-index range search, bit-exact special values, Clear,
// TrimExcess and the fail-fast enumerator. The erasure's restore (Math.Round plus a power-of-ten scale) must
// reproduce every bit under the AOT compiler exactly as under the JIT.
{
    var series = new CompressedTimeSeries(8);
    var expected = new List<(long, double)>();
    long t = 1_700_000_000_000;
    long[] steps = { 1_000, 1_000, 1_003, 997, 1_200, 5_000, 0, 3_000_000_000, 1_000 };
    double[] values = { 50.3, 50.3, 50.4, 51, 51.25, 0.1 + 0.2, double.NaN, -0.0, 1e300, 99.99, 100.01, double.Epsilon };
    for (int i = 0; i < 200; i++)
    {
        t += steps[i % steps.Length];
        double v = values[i % values.Length];
        series.Append(t, v);
        expected.Add((t, v));
    }

    bool exact = series.Count == expected.Count;
    int index = 0;
    foreach (TimeSeriesPoint p in series)
    {
        exact &= p.Timestamp == expected[index].Item1
            && BitConverter.DoubleToInt64Bits(p.Value) == BitConverter.DoubleToInt64Bits(expected[index].Item2);
        index++;
    }
    Check(exact && index == 200, "CompressedTimeSeries round-trips every bucket and storage mode bit for bit");

    long from = expected[100].Item1;
    long to = expected[120].Item1;
    int inRange = 0;
    foreach (TimeSeriesPoint p in series.GetRange(from, to)) inRange++;
    Check(inRange == expected.Count(e => e.Item1 >= from && e.Item1 <= to), "CompressedTimeSeries GetRange");
    Check(series.TryGetFirst(out TimeSeriesPoint first) && first.Timestamp == expected[0].Item1
        && series.TryGetLast(out TimeSeriesPoint last) && last.Timestamp == expected[^1].Item1,
        "CompressedTimeSeries TryGetFirst / TryGetLast");

    var gauge = new CompressedTimeSeries();
    for (int i = 0; i < 10_000; i++) gauge.Append(i * 1_000L, Math.Round(50 + (i % 7) * 0.1, 1));
    // Every sample changes; without erasure each tenth would cost ~50 bits of binary noise.
    Check(gauge.BitsPerPoint < 24, $"CompressedTimeSeries erases decimal noise ({gauge.BitsPerPoint:F1} bits a point)");

    var live = series.GetEnumerator();
    series.Append(t, 1);
    bool threw = false;
    try { live.MoveNext(); } catch (InvalidOperationException) { threw = true; }
    Check(threw, "CompressedTimeSeries Append invalidates an enumerator");

    series.TrimExcess();
    Check(series.Count == 201 && series.Last().Value == 1, "CompressedTimeSeries TrimExcess keeps the points");
    series.Clear();
    Check(series.Count == 0 && !series.GetEnumerator().MoveNext(), "CompressedTimeSeries Clear");
}

// PersistentVector - immutable indexed sequence over a 32-way bit-partitioned trie. Exercise the
// IEnumerable constructor, the tail and trie read paths, all three persistent operations across the
// 1,057-element root-growth boundary, the builder's owned tail, and the chunked struct enumerator.
{
    var pv = new PersistentVector<int>(new[] { 1, 2, 3 });
    Check(pv.Count == 3 && pv[0] == 1 && pv[2] == 3, "PersistentVector construct + indexer");
    Check(pv.Add(4).Count == 4 && pv.Count == 3, "PersistentVector Add leaves the receiver alone");
    Check(pv.SetItem(1, 9)[1] == 9 && pv[1] == 2, "PersistentVector SetItem leaves the receiver alone");
    Check(pv.RemoveLast().Count == 2, "PersistentVector RemoveLast");
    Check(PersistentVector<int>.Empty.IsEmpty, "PersistentVector Empty");

    // Past 1,057 the root grows a level, which is the branch that re-parents the old root.
    var deep = PersistentVector<int>.Empty;
    for (int i = 0; i < 2000; i++) deep = deep.Add(i);
    Check(deep.Count == 2000 && deep[0] == 0 && deep[1056] == 1056 && deep[1999] == 1999,
        "PersistentVector two-level trie reads");
    for (int i = 0; i < 1000; i++) deep = deep.RemoveLast();
    Check(deep.Count == 1000 && deep[999] == 999, "PersistentVector drain collapses the trie");

    var builder = new PersistentVector<int>.Builder();
    builder.AddRange(Enumerable.Range(0, 100));
    var snapshot = builder.ToImmutable();
    builder.Add(-1);
    Check(snapshot.Count == 100 && builder.Count == 101, "PersistentVector builder isolates its snapshots");

    int sum = 0;
    foreach (int x in snapshot) sum += x;
    Check(sum == 4950, "PersistentVector chunked enumeration");
    Check(snapshot.ToArray().Length == 100, "PersistentVector ToArray");
}

// PersistentHashMap - immutable CHAMP map. Exercise the IEnumerable constructor, the trie read paths at a
// depth that needs several levels, Add / SetItem / Remove, the out-of-band default-key slot, the builder's
// ownership token, and the inline-stack struct enumerator.
{
    var phm = new PersistentHashMap<int, string, Int32WangNaiveHasher>(
        new[] { new KeyValuePair<int, string>(1, "one"), new KeyValuePair<int, string>(2, "two") });
    Check(phm.Count == 2 && phm[1] == "one", "PersistentHashMap construct + indexer");
    Check(phm.Add(3, "three").Count == 3 && phm.Count == 2, "PersistentHashMap Add leaves the receiver alone");
    Check(phm.SetItem(1, "uno")[1] == "uno" && phm[1] == "one", "PersistentHashMap SetItem leaves the receiver alone");
    Check(phm.Remove(1).Count == 1 && phm.ContainsKey(1), "PersistentHashMap Remove leaves the receiver alone");
    Check(PersistentHashMap<int, string, Int32WangNaiveHasher>.Empty.IsEmpty, "PersistentHashMap Empty");

    // The out-of-band default-key entry never reaches the hasher.
    var withZero = phm.Add(0, "zero");
    Check(withZero.Count == 3 && withZero[0] == "zero", "PersistentHashMap default-key slot");

    var deepMap = PersistentHashMap<int, int, Int32WangNaiveHasher>.Empty;
    for (int i = 0; i < 3000; i++) deepMap = deepMap.Add(i, i * 2);
    Check(deepMap.Count == 3000 && deepMap[0] == 0 && deepMap[2999] == 5998, "PersistentHashMap multi-level reads");
    for (int i = 0; i < 2000; i++) deepMap = deepMap.Remove(i);
    Check(deepMap.Count == 1000 && deepMap[2000] == 4000, "PersistentHashMap removal collapses the trie");

    var mapBuilder = new PersistentHashMap<int, int, Int32WangNaiveHasher>.Builder();
    for (int i = 0; i < 500; i++) mapBuilder.Add(i, i);
    var mapSnapshot = mapBuilder.ToImmutable();

    // Key 317 lives in the trie, so overwriting it is what actually drives the ownership token: the builder
    // must fork the nodes it now shares with mapSnapshot rather than write through them. Key 0 is the
    // out-of-band slot and exercises none of that, so both are checked.
    mapBuilder[317] = -317;
    mapBuilder[0] = -1;
    mapBuilder.Remove(499);
    Check(mapSnapshot.Count == 500 && mapSnapshot[317] == 317 && mapSnapshot[0] == 0 && mapSnapshot[499] == 499,
        "PersistentHashMap builder isolates its snapshots");
    Check(mapBuilder.Count == 499 && mapBuilder[317] == -317 && mapBuilder[0] == -1,
        "PersistentHashMap builder keeps its own edits");

    long total = 0;
    foreach (var entry in mapSnapshot) total += entry.Value;
    Check(total == 124750, "PersistentHashMap struct enumeration");
    Check(mapSnapshot.Keys.Count == 500 && mapSnapshot.Values.Count == 500, "PersistentHashMap key/value views");
}

// PersistentSortedMap - immutable path-copying B+ tree, PersistentHashMap's sorted sibling. Exercise the
// IEnumerable constructor from an unsorted source, Add / SetItem / Remove at a depth that needs several
// levels (so splits, borrows and merges all run), the ordered surface, a null reference key stored inline
// under a __Canon-shared instantiation, the builder's ownership token, and the struct enumerators.
{
    var psm = new PersistentSortedMap<int, string, DefaultComparer<int>>(
        new[] { new KeyValuePair<int, string>(2, "two"), new KeyValuePair<int, string>(1, "one") });
    Check(psm.Count == 2 && psm[1] == "one" && psm.Min.Key == 1, "PersistentSortedMap construct + indexer");
    Check(psm.Add(3, "three").Count == 3 && psm.Count == 2, "PersistentSortedMap Add leaves the receiver alone");
    Check(psm.SetItem(1, "uno")[1] == "uno" && psm[1] == "one", "PersistentSortedMap SetItem leaves the receiver alone");
    Check(psm.Remove(1).Count == 1 && psm.ContainsKey(1), "PersistentSortedMap Remove leaves the receiver alone");
    Check(PersistentSortedMap<int, string, DefaultComparer<int>>.Empty.IsEmpty, "PersistentSortedMap Empty");

    var deepSorted = PersistentSortedMap<int, int, DefaultComparer<int>>.Empty;
    for (int i = 2999; i >= 0; i--) deepSorted = deepSorted.Add(i, i * 2);
    Check(deepSorted.Count == 3000 && deepSorted[0] == 0 && deepSorted[2999] == 5998, "PersistentSortedMap multi-level reads");
    Check(deepSorted.TryGetLowerBound(500, out var sortedLower) && sortedLower.Key == 500, "PersistentSortedMap lower bound");
    Check(deepSorted.TryGetUpperBound(500, out var sortedUpper) && sortedUpper.Key == 501, "PersistentSortedMap upper bound");

    int sortedScanned = 0;
    foreach (var entry in deepSorted.EnumerateRange(100, 150)) sortedScanned++;
    Check(sortedScanned == 50, "PersistentSortedMap range scan");

    for (int i = 0; i < 3000; i += 2) deepSorted = deepSorted.Remove(i);
    Check(deepSorted.Count == 1500 && deepSorted.Min.Key == 1 && deepSorted.Max.Key == 2999,
        "PersistentSortedMap removal rebalances the tree");

    // A reference key shares one __Canon body across instantiations; null orders first under Comparer<T>.Default.
    var named = PersistentSortedMap<string, int, DefaultComparer<string>>.Empty.Add("b", 2).Add(null!, 0).Add("a", 1);
    Check(named.Count == 3 && named[null!] == 0 && named.Min.Key is null && named.Max.Key == "b",
        "PersistentSortedMap null reference key stored inline");

    var sortedBuilder = new PersistentSortedMap<int, int, DefaultComparer<int>>.Builder();
    for (int i = 0; i < 500; i++) sortedBuilder.Add(i, i);
    var sortedSnapshot = sortedBuilder.ToImmutable();

    // Overwriting a key the snapshot shares is what drives the ownership token: the builder must copy the
    // path it now shares with sortedSnapshot rather than write through it.
    sortedBuilder[317] = -317;
    sortedBuilder.Remove(499);
    Check(sortedSnapshot.Count == 500 && sortedSnapshot[317] == 317 && sortedSnapshot[499] == 499,
        "PersistentSortedMap builder isolates its snapshots");
    Check(sortedBuilder.Count == 499 && sortedBuilder[317] == -317, "PersistentSortedMap builder keeps its own edits");

    long sortedTotal = 0;
    int sortedPrevious = int.MinValue;
    foreach (var entry in sortedSnapshot)
    {
        Check(entry.Key > sortedPrevious, "PersistentSortedMap enumerates in ascending key order");
        sortedPrevious = entry.Key;
        sortedTotal += entry.Value;
    }

    Check(sortedTotal == 124750, "PersistentSortedMap struct enumeration");
    Check(sortedSnapshot.Keys.Count == 500 && sortedSnapshot.Values.Count == 500, "PersistentSortedMap key/value views");
}

// PersistentSortedSet - immutable path-copying B+ tree, PersistentSortedMap's tree without the value array.
// Exercise the deduping IEnumerable constructor, Add / Remove and their no-op receivers at a depth that needs
// several levels, the ordered surface, a null reference element stored inline under a __Canon-shared
// instantiation, the comparer-keyed set algebra (which sorts through a struct comparer), the builder's
// ownership token, and the struct enumerators.
{
    var pss = new PersistentSortedSet<int, DefaultComparer<int>>(new[] { 3, 1, 3, 2 });
    Check(pss.Count == 3 && pss.Min == 1 && pss.Max == 3, "PersistentSortedSet construct dedupes and sorts");
    Check(pss.Add(4).Count == 4 && pss.Count == 3, "PersistentSortedSet Add leaves the receiver alone");
    Check(ReferenceEquals(pss, pss.Add(2)), "PersistentSortedSet Add of a present element returns the receiver");
    Check(pss.Remove(1).Count == 2 && pss.Contains(1), "PersistentSortedSet Remove leaves the receiver alone");
    Check(PersistentSortedSet<int, DefaultComparer<int>>.Empty.IsEmpty, "PersistentSortedSet Empty");

    var deepSet = PersistentSortedSet<int, DefaultComparer<int>>.Empty;
    for (int i = 2999; i >= 0; i--) deepSet = deepSet.Add(2 * i);
    Check(deepSet.Count == 3000 && deepSet.Contains(0) && deepSet.Contains(5998) && !deepSet.Contains(5),
        "PersistentSortedSet multi-level reads");
    Check(deepSet.TryGetLowerBound(501, out int setCeiling) && setCeiling == 502, "PersistentSortedSet lower bound");
    Check(deepSet.TryGetFloor(501, out int setFloor) && setFloor == 500, "PersistentSortedSet floor");

    int setScanned = 0;
    foreach (int item in deepSet.EnumerateRange(100, 200)) setScanned++;
    Check(setScanned == 50, "PersistentSortedSet range scan");

    for (int i = 0; i < 3000; i += 2) deepSet = deepSet.Remove(4 * (i / 2));
    Check(deepSet.Count == 1500 && deepSet.Min == 2 && deepSet.Max == 5998, "PersistentSortedSet removal rebalances the tree");

    var setNames = PersistentSortedSet<string, DefaultComparer<string>>.Empty.Add("b").Add(null!).Add("a");
    Check(setNames.Count == 3 && setNames.Contains(null!) && setNames.Min is null && setNames.Max == "b",
        "PersistentSortedSet null reference element stored inline");
    Check(setNames.Intersect(new[] { "b", "c", "b" }).Count == 1 && setNames.SymmetricExcept(new[] { "a", "c" }).Count == 3,
        "PersistentSortedSet set algebra");
    Check(setNames.SetEquals(new[] { "a", "b", null!, "a" }) && setNames.IsProperSupersetOf(new[] { "a" }),
        "PersistentSortedSet set queries");

    var setBuilder = new PersistentSortedSet<int, DefaultComparer<int>>.Builder();
    for (int i = 0; i < 500; i++) setBuilder.Add(i);
    var setSnapshot = setBuilder.ToImmutable();
    setBuilder.Remove(317);
    setBuilder.Add(-1);
    Check(setSnapshot.Count == 500 && setSnapshot.Contains(317) && !setSnapshot.Contains(-1),
        "PersistentSortedSet builder isolates its snapshots");

    long setTotal = 0;
    foreach (int item in setSnapshot) setTotal += item;
    Check(setTotal == 124750, "PersistentSortedSet struct enumeration");
}

// PersistentHashSet - immutable CHAMP set, the map's trie without the value array. Exercise the deduping
// IEnumerable constructor, the trie read paths at a depth that needs several levels, Add / Remove and their
// no-op receivers, the out-of-band default and null elements, the builder-driven set algebra, the
// IReadOnlySet<T> queries, the builder's ownership token, and the inline-stack struct enumerator.
{
    var phs = new PersistentHashSet<int, Int32WangNaiveHasher>(new[] { 1, 2, 2 });
    Check(phs.Count == 2 && phs.Contains(1) && phs.Contains(2), "PersistentHashSet construct dedupes");
    Check(phs.Add(3).Count == 3 && phs.Count == 2, "PersistentHashSet Add leaves the receiver alone");
    Check(ReferenceEquals(phs, phs.Add(1)), "PersistentHashSet Add of a present element returns the receiver");
    Check(phs.Remove(1).Count == 1 && phs.Contains(1), "PersistentHashSet Remove leaves the receiver alone");
    Check(PersistentHashSet<int, Int32WangNaiveHasher>.Empty.IsEmpty, "PersistentHashSet Empty");
    Check(phs.Add(0).Contains(0) && phs.Add(0).Count == 3, "PersistentHashSet default-element slot");

    // StringFnV1AHasher throws on null; the out-of-band flag keeps the null element away from it.
    var names = PersistentHashSet<string, StringFnV1AHasher>.Empty.Add("alpha").Add(null!);
    Check(names.Count == 2 && names.Contains(null!) && names.TryGetValue("alpha", out string? alpha) && alpha == "alpha",
        "PersistentHashSet null element + TryGetValue");

    var deepSet = PersistentHashSet<int, Int32WangNaiveHasher>.Empty;
    for (int i = 0; i < 3000; i++) deepSet = deepSet.Add(i);
    Check(deepSet.Count == 3000 && deepSet.Contains(0) && deepSet.Contains(2999), "PersistentHashSet multi-level reads");
    for (int i = 0; i < 2000; i++) deepSet = deepSet.Remove(i);
    Check(deepSet.Count == 1000 && deepSet.Contains(2000) && !deepSet.Contains(1999), "PersistentHashSet removal collapses the trie");

    Check(phs.Union(new[] { 2, 3 }).Count == 3 && phs.Except(new[] { 1 }).Count == 1, "PersistentHashSet Union / Except");
    Check(phs.Intersect(new[] { 2, 9 }).Count == 1 && phs.SymmetricExcept(new[] { 2, 9 }).Count == 2,
        "PersistentHashSet Intersect / SymmetricExcept");
    Check(phs.IsSubsetOf(new[] { 1, 2, 3 }) && phs.IsProperSupersetOf(new[] { 1 }) && phs.SetEquals(new[] { 2, 1 })
        && phs.Overlaps(new[] { 2 }), "PersistentHashSet IReadOnlySet queries");

    var setBuilder = new PersistentHashSet<int, Int32WangNaiveHasher>.Builder();
    for (int i = 0; i < 500; i++) setBuilder.Add(i);
    var setSnapshot = setBuilder.ToImmutable();

    // Element 317 lives in the trie, so removing it is what actually drives the ownership token: the builder
    // must fork the nodes it now shares with setSnapshot rather than write through them.
    setBuilder.Remove(317);
    setBuilder.Add(9999);
    Check(setSnapshot.Count == 500 && setSnapshot.Contains(317) && !setSnapshot.Contains(9999),
        "PersistentHashSet builder isolates its snapshots");
    Check(setBuilder.Count == 500 && !setBuilder.Contains(317) && setBuilder.Contains(9999),
        "PersistentHashSet builder keeps its own edits");

    long setTotal = 0;
    foreach (int item in setSnapshot) setTotal += item;
    Check(setTotal == 124750, "PersistentHashSet struct enumeration");
}

// DisjointSet — union-find over arbitrary elements. Exercise add, auto-adding union, the
// merge/no-op return, representative find, connectivity queries, component sizing, the set
// count, growth across many singletons, grouped components, and the struct enumerator.
{
    var ds = new DisjointSet<int>(new[] { 1, 2, 3, 4 });
    Check(ds.Count == 4 && ds.SetCount == 4, "DisjointSet seeds singletons");

    Check(ds.Union(1, 2) && ds.Union(3, 4), "DisjointSet union merges");
    Check(ds.Union(2, 3), "DisjointSet union joins two components");
    Check(!ds.Union(1, 4), "DisjointSet union of already-connected is a no-op");
    Check(ds.SetCount == 1 && ds.Connected(1, 4), "DisjointSet all connected");
    Check(ds.ComponentSize(1) == 4 && ds.Find(1).Equals(ds.Find(4)), "DisjointSet component size + shared representative");

    Check(ds.Union(10, 20), "DisjointSet union auto-adds missing elements");
    Check(ds.Contains(10) && !ds.Connected(1, 10), "DisjointSet distinct components");

    var grown = new DisjointSet<int>(0);
    for (int i = 1; i < 500; i++) grown.Union(i - 1, i);
    Check(grown.Count == 500 && grown.SetCount == 1 && grown.ComponentSize(0) == 500, "DisjointSet chain union across growth");

    var comps = ds.GetComponents();
    Check(comps.Count == ds.SetCount, "DisjointSet GetComponents count");

    var order = new List<int>();
    foreach (int x in new DisjointSet<int>(new[] { 7, 8, 9 })) order.Add(x);
    Check(order.Count == 3 && order[0] == 7 && order[2] == 9, "DisjointSet insertion-order enumeration");
}

// IndexedPriorityQueue — addressable binary min-heap. Exercise enqueue/peek/dequeue
// min-order, the decrease-key Update, arbitrary Remove, priority lookups, and growth.
{
    var pq = new IndexedPriorityQueue<int, int, Int32WangNaiveHasher>();
    pq.Enqueue(1, 30);
    pq.Enqueue(2, 10);
    pq.Enqueue(3, 20);
    Check(pq.Count == 3 && pq.Peek() == 2, "IndexedPriorityQueue min at top");
    Check(!pq.TryEnqueue(2, 5), "IndexedPriorityQueue rejects duplicate element");

    pq.Update(3, 1); // decrease-key
    Check(pq.Peek() == 3 && pq.GetPriority(3) == 1, "IndexedPriorityQueue decrease-key");
    Check(pq.Remove(1, out int removed) && removed == 30, "IndexedPriorityQueue remove arbitrary out value");
    Check(pq.TryGetPriority(2, out int p2) && p2 == 10 && !pq.Contains(1), "IndexedPriorityQueue priority lookup + absence");

    Check(pq.Dequeue() == 3 && pq.Dequeue() == 2 && pq.Count == 0, "IndexedPriorityQueue dequeue order");

    var grown = new IndexedPriorityQueue<int, int, Int32WangNaiveHasher>(0);
    for (int i = 500; i > 0; i--) grown.Enqueue(i, i);
    Check(grown.Count == 500 && grown.Peek() == 1, "IndexedPriorityQueue enqueue across growth");
    var prev = int.MinValue;
    var monotonic = true;
    while (grown.TryDequeue(out _, out int pr)) { if (pr < prev) monotonic = false; prev = pr; }
    Check(monotonic, "IndexedPriorityQueue drains in ascending priority order");

    var maxHeap = new IndexedPriorityQueue<string, int, DefaultHasher<string>>(
        Comparer<int>.Create((a, b) => b.CompareTo(a)));
    maxHeap.Enqueue("a", 1);
    maxHeap.Enqueue("b", 3);
    maxHeap.Enqueue("c", 2);
    Check(maxHeap.Dequeue() == "b", "IndexedPriorityQueue custom comparer (max-heap)");
}

// MinMaxHeap — double-ended priority queue. Exercise both ends, the fused push-pops,
// duplicates, the O(n) heapify constructor, and a custom struct comparer.
{
    var heap = new MinMaxHeap<string, int>();
    heap.Enqueue("mid", 5);
    heap.Enqueue("low", 1);
    heap.Enqueue("high", 9);
    heap.Enqueue("mid", 5);
    Check(heap.Count == 4 && heap.PeekMin() == "low" && heap.PeekMax() == "high", "MinMaxHeap both ends");
    Check(heap.DequeueMax() == "high" && heap.DequeueMin() == "low", "MinMaxHeap dequeue both ends");
    Check(heap.EnqueueDequeueMax("cap", 7) == "cap" && heap.EnqueueDequeueMax("floor", 0) == "mid", "MinMaxHeap EnqueueDequeueMax");
    Check(heap.EnqueueDequeueMin("top", 8) == "floor" && heap.PeekMax() == "top", "MinMaxHeap EnqueueDequeueMin");

    var built = new MinMaxHeap<int, int>(Enumerable.Range(0, 500).Select(i => (i, (i * 7919) % 500)));
    var lows = true;
    for (int expected = 0; expected < 250; expected++)
    {
        if (!built.TryDequeueMin(out _, out int lo) || lo != expected) lows = false;
        if (!built.TryDequeueMax(out _, out int hi) || hi != 499 - expected) lows = false;
    }
    Check(lows && built.Count == 0, "MinMaxHeap heapify constructor drains in order from both ends");

    var inverted = new MinMaxHeap<int, int, DescendingIntComparer>(new DescendingIntComparer());
    inverted.Enqueue(1, 1);
    inverted.Enqueue(3, 3);
    inverted.Enqueue(2, 2);
    Check(inverted.PeekMin() == 3 && inverted.PeekMax() == 1, "MinMaxHeap custom struct comparer");
}

// RadixHeap — monotone priority queue over ulong priorities. Exercise enqueue / peek / dequeue
// order, the Floor that dequeue raises and peek leaves alone, the below-floor rejection, the
// widest (top-bit) bucket, the O(n) seeded constructor, and a reference-type element.
{
    var radix = new RadixHeap<string>();
    radix.Enqueue("mid", 50);
    radix.Enqueue("low", 10);
    radix.Enqueue("top", ulong.MaxValue);
    radix.Enqueue("mid", 50);
    Check(radix.Count == 4 && radix.Peek() == "low" && radix.Floor == 0, "RadixHeap peek leaves Floor alone");
    Check(radix.Dequeue() == "low" && radix.Floor == 10, "RadixHeap dequeue raises Floor");
    var rejected = false;
    try { radix.Enqueue("late", 9); }
    catch (ArgumentOutOfRangeException) { rejected = true; }
    Check(rejected && radix.Count == 3, "RadixHeap rejects a priority below Floor");
    radix.Enqueue("floor", 10);
    Check(radix.TryDequeue(out var atFloor, out var atFloorPriority) && atFloor == "floor" && atFloorPriority == 10, "RadixHeap accepts a priority equal to Floor");
    Check(radix.Dequeue() == "mid" && radix.Dequeue() == "mid" && radix.Floor == 50, "RadixHeap duplicate priorities");
    Check(radix.Dequeue() == "top" && radix.Floor == ulong.MaxValue && radix.Count == 0, "RadixHeap top-bit bucket");
    Check(!radix.TryPeek(out _, out _) && !radix.TryDequeue(out _, out _), "RadixHeap empty Try* paths");
    radix.Clear();
    Check(radix.Floor == 0, "RadixHeap Clear resets Floor");

    var seeded = new RadixHeap<int>(Enumerable.Range(0, 500).Select(i => (i, (ulong)((i * 7919) % 500) * 1_000_003UL)));
    var inOrder = true;
    for (int expected = 0; expected < 500; expected++)
    {
        if (!seeded.TryDequeue(out _, out var p) || p != (ulong)expected * 1_000_003UL) inOrder = false;
    }
    Check(inOrder && seeded.Count == 0, "RadixHeap seeded constructor drains in priority order");
    seeded.TrimExcess();
}

// SparseSet — bounded-universe sparse integer set (Briggs–Torczon). Exercise add /
// contains / swap-remove, the out-of-range rejection, the O(1) clear-then-reuse path
// (which must reject stale sparse entries), and the dense-array enumerator.
{
    var ss = new SparseSet(64);
    for (int i = 0; i < 10; i++) ss.Add(i);
    Check(ss.Count == 10 && ss.Universe == 64 && ss.Contains(0) && ss.Contains(9), "SparseSet add + contains");
    Check(!ss.TryAdd(5), "SparseSet.TryAdd duplicate");
    Check(!ss.Contains(64) && !ss.Contains(-1), "SparseSet out-of-range reads absent");
    Check(ss.Remove(5) && !ss.Contains(5) && ss.Contains(9), "SparseSet swap-remove keeps survivors");

    ss.Clear();
    Check(ss.Count == 0 && !ss.Contains(0) && !ss.Contains(9), "SparseSet O(1) clear rejects stale entries");
    ss.Add(9); // 9 was present before Clear — must not false-positive until re-added
    Check(ss.Count == 1 && ss.Contains(9) && !ss.Contains(0), "SparseSet reusable after clear");

    var reached = new SparseSet(128, new[] { 3, 3, 7, 1, 7 }); // dedupes
    var seen = new List<int>();
    foreach (int x in reached) seen.Add(x);
    Check(reached.Count == 3 && seen.Count == 3, "SparseSet source ctor dedupe + enumeration");
    ((ISet<int>)reached).UnionWith(new[] { 1, 2 });
    Check(reached.Count == 4 && reached.Contains(2), "SparseSet ISet<int> union within universe");
}

// HierarchicalBitSet — ordered bounded-universe integer set (a bit vector under a 64-ary tree of
// summary words). Exercise add / remove across a word boundary, the four ordered queries and min / max
// through a three-level tree, the ascending struct enumerator and a range scan.
{
    var hb = new HierarchicalBitSet(10_000, new[] { 9_000, 5, 70, 5 }); // dedupes
    Check(hb.Count == 3 && hb.Universe == 10_000 && hb.Contains(70) && !hb.Contains(-1), "HierarchicalBitSet source ctor + contains");
    Check(hb.TryGetLowerBound(6, out int lower) && lower == 70, "HierarchicalBitSet.TryGetLowerBound");
    Check(hb.TryGetUpperBound(70, out int upper) && upper == 9_000, "HierarchicalBitSet.TryGetUpperBound");
    Check(hb.TryGetFloor(8_999, out int floor) && floor == 70, "HierarchicalBitSet.TryGetFloor");
    Check(hb.TryGetPredecessor(70, out int predecessor) && predecessor == 5, "HierarchicalBitSet.TryGetPredecessor");
    Check(hb.TryGetMin(out int hbMin) && hbMin == 5 && hb.TryGetMax(out int hbMax) && hbMax == 9_000, "HierarchicalBitSet min / max");

    Check(hb.Remove(70) && hb.TryGetLowerBound(6, out lower) && lower == 9_000, "HierarchicalBitSet remove clears the summary");
    var ordered = new List<int>();
    foreach (int x in hb) ordered.Add(x);
    Check(ordered.Count == 2 && ordered[0] == 5 && ordered[1] == 9_000, "HierarchicalBitSet ascending enumeration");
    var ranged = new List<int>();
    foreach (int x in hb.EnumerateRange(6, 10_000)) ranged.Add(x);
    Check(ranged.Count == 1 && ranged[0] == 9_000, "HierarchicalBitSet.EnumerateRange");
    ((ISet<int>)hb).UnionWith(new[] { 1, 2 });
    Check(hb.Count == 4 && hb.Contains(2), "HierarchicalBitSet ISet<int> union within universe");
}

// SparseMap — the dictionary half of the sparse tier. Exercise the indexer's insert and
// overwrite paths, the swap-remove that has to carry the moved entry's value with it, the
// split Clear contract on a reference-holding TValue, and the Keys / Values struct views.
{
    var sm = new SparseMap<string>(64);
    for (int i = 0; i < 10; i++) sm[i] = $"v{i}";
    Check(sm.Count == 10 && sm.Universe == 64 && sm[0] == "v0" && sm[9] == "v9", "SparseMap indexer insert");
    sm[3] = "changed";
    Check(sm.Count == 10 && sm[3] == "changed", "SparseMap indexer overwrite keeps the count");
    Check(!sm.TryAdd(5, "dup"), "SparseMap.TryAdd duplicate");
    Check(!sm.ContainsKey(64) && !sm.ContainsKey(-1), "SparseMap out-of-range reads absent");
    Check(sm.Remove(2, out string? gone) && gone == "v2" && sm[9] == "v9", "SparseMap swap-remove carries values");
    Check(sm.ContainsValue("v9") && !sm.ContainsValue("v2"), "SparseMap ContainsValue scans the dense prefix");

    sm.Clear();
    Check(sm.Count == 0 && !sm.ContainsKey(0) && !sm.ContainsKey(9), "SparseMap clear rejects stale entries");
    sm[9] = "again"; // 9 was present before Clear — must not false-positive until re-added
    Check(sm.Count == 1 && sm[9] == "again" && !sm.ContainsKey(0), "SparseMap reusable after clear");

    var built = new SparseMap<int>(128, new[]
    {
        new KeyValuePair<int, int>(3, 30),
        new KeyValuePair<int, int>(7, 70),
        new KeyValuePair<int, int>(1, 10),
    });
    var keys = new List<int>();
    foreach (KeyValuePair<int, int> entry in built) keys.Add(entry.Key);
    Check(built.Count == 3 && keys.Count == 3, "SparseMap source ctor + enumeration");
    Check(built.Keys.Count == 3 && built.Values.Contains(70), "SparseMap Keys / Values views");
    Check(((IReadOnlyDictionary<int, int>)built)[7] == 70, "SparseMap IReadOnlyDictionary indexer");
}

// SlotMap — the generational slot map. Exercise Add's key issue, a remove that must keep every
// other key valid, slot reuse under a new version (the retired key must stay absent), the
// reference-releasing Clear, and the IReadOnlyDictionary forwarders.
{
    var slots = new SlotMap<string>();
    var issued = new List<SlotKey>();
    for (int i = 0; i < 10; i++) issued.Add(slots.Add($"v{i}"));
    Check(slots.Count == 10 && slots[issued[0]] == "v0" && slots[issued[9]] == "v9", "SlotMap Add issues resolvable keys");
    Check(!slots.ContainsKey(default), "SlotMap default key is absent");
    Check(slots.Remove(issued[2], out string? gone) && gone == "v2" && slots[issued[9]] == "v9", "SlotMap remove keeps other keys");

    SlotKey reused = slots.Add("reused");
    Check(reused != issued[2] && !slots.ContainsKey(issued[2]) && slots[reused] == "reused", "SlotMap reused slot gets a new version");
    slots[reused] = "overwritten";
    Check(slots[reused] == "overwritten" && slots.ContainsValue("overwritten"), "SlotMap indexer overwrite");

    var ints = new SlotMap<int>(4);
    SlotKey a = ints.Add(1);
    ints.Add(2);
    Check(ints.Remove(a) && ints.Count == 1 && !ints.ContainsKey(default), "SlotMap value-type remove");

    var keys = new List<SlotKey>();
    foreach (KeyValuePair<SlotKey, string?> entry in slots) keys.Add(entry.Key);
    Check(keys.Count == slots.Count && slots.Keys.Count == 10 && slots.Values.Contains("v9"), "SlotMap enumeration and views");
    Check(((IReadOnlyDictionary<SlotKey, string?>)slots)[issued[0]] == "v0", "SlotMap IReadOnlyDictionary indexer");

    slots.Clear();
    Check(slots.Count == 0 && !slots.ContainsKey(issued[0]) && !slots.ContainsKey(reused), "SlotMap clear retires every key");
}

// CompressedIntSet — chunk-compressed 32-bit integer set. Drive every one of the three
// container forms (sorted array, bitmap, run-length) through the AOT compiler, plus the
// chunk-wise set algebra, the range add that produces runs, and Optimize.
{
    var cis = new CompressedIntSet(new[] { 5, 5, -3, 900_000, int.MinValue, int.MaxValue });
    Check(cis.Count == 5 && cis.Cardinality == 5, "CompressedIntSet source ctor dedupe");
    Check(cis.Contains(int.MinValue) && cis.Contains(int.MaxValue) && !cis.Contains(0),
        "CompressedIntSet spans the whole int range");

    var order = new List<int>();
    foreach (int x in cis) order.Add(x);
    Check(order.Count == 5 && order[0] == int.MinValue && order[4] == int.MaxValue,
        "CompressedIntSet enumerates in ascending signed order");

    // Past the array→bitmap crossover, then back down via Optimize.
    var dense = new CompressedIntSet();
    for (int i = 0; i < 5000; i++) dense.TryAdd(i * 2);
    Check(dense.Count == 5000 && dense.MemoryUsageInBytes >= 8192, "CompressedIntSet bitmap promotion");

    // A range add on a fresh chunk is stored as a single run pair.
    var runs = new CompressedIntSet();
    Check(runs.AddRange(1_000_000, 1_100_000) == 100_001, "CompressedIntSet AddRange");
    runs.Optimize();
    Check(runs.Count == 100_001 && runs.MemoryUsageInBytes < 1024, "CompressedIntSet run encoding");
    Check(runs.Contains(1_050_000) && !runs.Contains(1_100_001), "CompressedIntSet run probe");

    var left = new CompressedIntSet(new[] { 1, 2, 3, 900_000 });
    var right = new CompressedIntSet(new[] { 2, 3, 4 });
    Check(left.IntersectCount(right) == 2, "CompressedIntSet IntersectCount");
    left.IntersectWith(right);
    Check(left.Count == 2 && left.Contains(2) && left.Contains(3), "CompressedIntSet chunk-wise intersect");
    ((ISet<int>)left).UnionWith(new[] { -1, 3 });
    Check(left.Count == 3 && left.Contains(-1), "CompressedIntSet ISet<int> union");
    Check(((IReadOnlySet<int>)left).IsSubsetOf(new[] { -1, 2, 3, 7 }), "CompressedIntSet IReadOnlySet<int>");
}

// CompressedLongSet — the 64-bit sibling. It shares CompressedIntSet's container engine, so what
// this roots is the long wrapper: its 48-bit chunk keys, the long enumerator, the range add across
// several chunks past 2^32, and the chunk-wise algebra over the long instantiations.
{
    const long Big = 1L << 40;
    var cls = new CompressedLongSet(new[] { 5L, 5L, Big, Big + (1L << 32), long.MinValue, long.MaxValue });
    Check(cls.Count == 5 && cls.Cardinality == 5, "CompressedLongSet source ctor dedupe");
    Check(cls.Contains(Big) && cls.Contains(Big + (1L << 32)) && !cls.Contains(Big + 1),
        "CompressedLongSet keeps values sharing their low 32 bits apart");

    var order = new List<long>();
    foreach (long x in cls) order.Add(x);
    Check(order.Count == 5 && order[0] == long.MinValue && order[4] == long.MaxValue,
        "CompressedLongSet enumerates in ascending signed order");

    var runs = new CompressedLongSet();
    Check(runs.AddRange(Big - 70_000, Big + 70_000) == 140_001, "CompressedLongSet AddRange across chunks");
    runs.Optimize();
    Check(runs.Count == 140_001 && runs.MemoryUsageInBytes < 1024, "CompressedLongSet run encoding");

    var left = new CompressedLongSet(new[] { Big + 1, Big + 2, Big + 3 });
    var right = new CompressedLongSet(new[] { Big + 2, Big + 3, Big + 4 });
    Check(left.IntersectCount(right) == 2, "CompressedLongSet IntersectCount");
    left.IntersectWith(right);
    Check(left.Count == 2 && left.Contains(Big + 2), "CompressedLongSet chunk-wise intersect");
    Check(((IReadOnlySet<long>)left).IsSubsetOf(new[] { Big + 2, Big + 3, 7L }), "CompressedLongSet IReadOnlySet<long>");
}

// FenwickTree — Binary Indexed Tree over a numeric sequence. This is the one collection
// built on generic math (INumber<T>), so the static abstract interface members resolve
// through constrained calls the AOT compiler must specialize per T — worth pinning here
// over more than one T. Exercise the O(n) seeded build, point update, prefix / range sums,
// the indexer round-trip, the no-op update, clear-then-reuse, and the struct enumerator.
{
    var ft = new FenwickTree<long>(new long[] { 3, 1, 4, 1, 5, 9 });
    Check(ft.Count == 6 && ft.Total == 23, "FenwickTree seeded build + total");
    Check(ft.PrefixSum(0) == 0 && ft.PrefixSum(3) == 8 && ft.PrefixSum(6) == 23, "FenwickTree prefix sums");
    Check(ft.RangeSum(2, 5) == 10 && ft.RangeSum(4, 4) == 0, "FenwickTree range sum + empty range");

    ft.Add(0, 10);
    Check(ft[0] == 13 && ft.Total == 33, "FenwickTree point update");
    ft[1] = 100;
    Check(ft[1] == 100 && ft.Total == 132, "FenwickTree indexer set");

    var before = new List<long>();
    foreach (long v in ft) before.Add(v);
    Check(before.Count == 6 && before[0] == 13 && before[1] == 100, "FenwickTree enumerates logical values");

    ft.Add(2, 0); // no-op: must not invalidate the enumerator below
    var during = 0;
    foreach (long _ in ft) { ft[3] = ft[3]; during++; } // no-op assignment mid-enumeration
    Check(during == 6, "FenwickTree no-op update does not invalidate enumerators");

    ft.Clear();
    Check(ft.Count == 6 && ft.Total == 0 && ft[0] == 0, "FenwickTree clear resets values, keeps length");

    // A second T (and a larger tree) so the generic-math instantiation is exercised twice.
    var wide = new FenwickTree<int>(1000);
    for (int i = 0; i < 1000; i++) wide.Add(i, i);
    Check(wide.Total == 499_500 && wide.PrefixSum(10) == 45, "FenwickTree int instantiation at scale");
}

// SegmentTree — range aggregates over a struct monoid. Two ILC-specific things are pinned here. The fold
// arrives as a generic type argument, so every built-in monoid is a separate instantiation the compiler has
// to specialize ahead of time (and MinMonoid / MaxMonoid reach static abstract IMinMaxValue<T> members for
// their identity, the same generic-math shape as FenwickTree). And T is unconstrained, so a reference-typed
// element type must work with no JIT to fall back on. Exercise the O(n) seeded build, the point update, the
// range query at a non-power-of-two length (where the 2n layout's leaf rotation is live), Combine, clear and
// the struct enumerator.
{
    var st = new SegmentTree<long, MinMonoid<long>>(new long[] { 3, 1, 4, 1, 5, 9, 2 });
    Check(st.Count == 7 && st.Aggregate == 1, "SegmentTree seeded build + aggregate");
    Check(st.Query(0, 3) == 1 && st.Query(4, 7) == 2 && st.Query(2, 2) == long.MaxValue,
        "SegmentTree range queries + empty range");

    st[1] = 8;
    Check(st[1] == 8 && st.Query(0, 3) == 3, "SegmentTree point update refolds the path");

    st.Combine(0, 0);
    Check(st[0] == 0 && st.Aggregate == 0, "SegmentTree monoid-native update");

    var values = new List<long>();
    foreach (long v in st) values.Add(v);
    Check(values.Count == 7 && values[1] == 8, "SegmentTree enumerates logical values");

    st.Clear();
    Check(st.Count == 7 && st.Aggregate == long.MaxValue, "SegmentTree clear resets to identity, keeps length");

    // A second monoid over a second element type, so the fold really is specialized per instantiation.
    var masks = new SegmentTree<int, BitwiseAndMonoid<int>>(new[] { 0b1111, 0b1110, 0b1100 });
    Check(masks.Aggregate == 0b1100 && masks.Query(0, 2) == 0b1110, "SegmentTree bitwise-and instantiation");

    // A reference-typed element type, which has no value-type layout for ILC to specialize around.
    var words = new SegmentTree<string, AotConcatMonoid>(new[] { "a", "b", "c" });
    Check(words.Aggregate == "abc" && words.Query(1, 3) == "bc", "SegmentTree reference-typed elements");
    words[1] = "x";
    Check(words.Aggregate == "axc", "SegmentTree update under a fold that may throw");

    // A decimal sum throws when it overflows, and the update is undone.
    var money = new SegmentTree<decimal, SumMonoid<decimal>>(new[] { 1m, 2m, 3m, decimal.MaxValue - 10m });
    bool overflowed = false;
    try { money[0] = 100m; } catch (OverflowException) { overflowed = true; }
    Check(overflowed && money[0] == 1m && money.Query(0, 2) == 3m && money.Aggregate == decimal.MaxValue - 4m,
        "SegmentTree undoes an update whose fold throws");
}

// LazySegmentTree — range updates over a struct monoid and a struct range action. Two generic struct arguments
// now meet in one instantiation, and two of the shipped actions take a Nullable<T> update, so ILC has to compile
// the constrained IRangeAction<T, T?> calls ahead of time. A reference-typed element type rides along as it does
// for SegmentTree. Exercise the seeded build, range add over max, range assign over sums (including the null
// no-op), the indexer through pending updates, the struct enumerator's flush, and clear.
{
    var seats = new LazySegmentTree<int, int, MaxMonoid<int>, MinMaxAddAction<int>>(new int[10]);
    seats.Apply(2, 6, 1);
    seats.Apply(4, 8, 1);
    Check(seats.Aggregate == 2 && seats.Query(0, 4) == 1 && seats.Query(8, 10) == 0,
        "LazySegmentTree range add + range max");
    Check(seats[5] == 2 && seats[7] == 1, "LazySegmentTree indexer reads through pending updates");

    var ledger = new LazySegmentTree<long, long?, SumMonoid<long>, SumAssignAction<long>>(new long[] { 5, 5, 5, 5, 5, 5, 5 });
    ledger.Apply(1, 4, 2);
    ledger.Apply(0, 7, null);
    Check(ledger.Aggregate == 26 && ledger.Query(0, 3) == 9, "LazySegmentTree range assign + range sum");

    var adds = new LazySegmentTree<long, long, SumMonoid<long>, SumAddAction<long>>(new long[] { 1, 2, 3 });
    adds.Apply(0, 3, 10);
    var values = new List<long>();
    foreach (long v in adds) values.Add(v);
    Check(values.Count == 3 && values[0] == 11 && values[2] == 13, "LazySegmentTree enumerator flushes pending updates");

    var masks = new LazySegmentTree<uint, uint?, BitwiseOrMonoid<uint>, IdempotentAssignAction<uint>>(new uint[] { 1, 2, 4 });
    masks.Apply(0, 2, 8u);
    Check(masks.Aggregate == 12u, "LazySegmentTree idempotent assign instantiation");

    var words = new LazySegmentTree<string, string?, AotConcatMonoid, AotRepeatAssignAction>(new[] { "a", "b", "c", "d" });
    words.Apply(1, 3, "x");
    Check(words.Aggregate == "axxd" && words.Query(2, 4) == "xd", "LazySegmentTree reference-typed elements");

    adds.Clear();
    Check(adds.Count == 3 && adds.Aggregate == 0, "LazySegmentTree clear resets to identity, keeps length");
}

// AggregatingQueue — the sliding-window fold over a struct monoid. The same per-instantiation specialization
// SegmentTree needs, on a type whose hot path is different: an enqueue folds into a running value, and the dequeue
// that finds the front empty rebuilds the suffix folds in one pass. Exercise both, the ring growth across a wrap,
// a reference-typed element type, clear, and the struct enumerator.
{
    var window = new AggregatingQueue<int, MaxMonoid<int>>(4);
    int[] stream = { 5, 1, 3, 9, 2, 2, 8, 0, 7, 4 };
    int[] expectedMax = { 5, 5, 5, 9, 9, 9, 8, 8, 8, 7 };
    bool slidOk = true;
    for (int i = 0; i < stream.Length; i++)
    {
        if (window.Count == 3)
            window.Dequeue();
        window.Enqueue(stream[i]);
        slidOk &= window.Aggregate == expectedMax[i];
    }

    Check(slidOk && window.Capacity == 4, "AggregatingQueue sliding-window maximum without regrowth");

    var words = new AggregatingQueue<string, AotConcatMonoid>(new[] { "a", "b", "c", "d" });
    Check(words.Dequeue() == "a" && words.Aggregate == "bcd", "AggregatingQueue flip keeps the fold in order");
    words.Enqueue("e");
    words.Enqueue("f");
    Check(words.Capacity == 8 && words.Aggregate == "bcdef" && words.Peek() == "b",
        "AggregatingQueue growth across a wrap");

    var seen = new List<string>();
    foreach (string w in words) seen.Add(w);
    Check(string.Concat(seen) == "bcdef", "AggregatingQueue enumerates oldest first");

    words.Clear();
    Check(words.Count == 0 && words.Aggregate == "" && !words.TryDequeue(out _), "AggregatingQueue clear");

    var flags = new AggregatingQueue<int, BitwiseOrMonoid<int>>();
    flags.Enqueue(0b0001);
    flags.Enqueue(0b0100);
    flags.Dequeue();
    Check(flags.Aggregate == 0b0100, "AggregatingQueue bitwise-or instantiation");
}

// SparseTable — the build-once half of the range-aggregate space. Everything SegmentTree pins about ILC and
// struct monoids applies here too, plus one thing specific to this type: the fold arrives constrained to
// IIdempotentMonoid<T> rather than IMonoid<T>, so the compiler has to specialize against a *derived* generic
// interface, and the shipped monoids reach it through a second inheritance hop. Exercise the seeded build, the
// O(1) query at a non-power-of-two length (where the two windows genuinely overlap), the empty range, the
// reported shape, and the struct enumerator.
{
    var sp = new SparseTable<long, MinMonoid<long>>(new long[] { 3, 1, 4, 1, 5, 9, 2 });
    Check(sp.Count == 7 && sp.LevelCount == 3 && sp.Aggregate == 1, "SparseTable seeded build + aggregate");
    Check(sp.Query(0, 3) == 1 && sp.Query(4, 7) == 2 && sp.Query(2, 2) == long.MaxValue,
        "SparseTable range queries + empty range");
    Check(sp.Query(1, 6) == 1 && sp.Query(2, 5) == 1, "SparseTable overlapping-window queries");
    Check(sp[0] == 3 && sp[6] == 2, "SparseTable indexer reads the first row");
    Check(sp.IndexSizeInBytes == 3L * 7 * sizeof(long), "SparseTable reports its cell count");

    var spValues = new List<long>();
    foreach (long v in sp) spValues.Add(v);
    Check(spValues.Count == 7 && spValues[5] == 9, "SparseTable enumerates its values");

    // A second monoid over a second element type, so the fold really is specialized per instantiation, and a
    // reference-typed element type, which has no value-type layout for ILC to specialize around.
    var spMasks = new SparseTable<int, BitwiseOrMonoid<int>>(new[] { 0b0001, 0b0010, 0b0100 });
    Check(spMasks.Aggregate == 0b0111 && spMasks.Query(0, 2) == 0b0011, "SparseTable bitwise-or instantiation");

    var spWords = new SparseTable<string, AotFirstNonEmptyMonoid>(new[] { "", "b", "c" });
    Check(spWords.Aggregate == "b" && spWords.Query(2, 3) == "c", "SparseTable reference-typed elements");
}

// KdTree — the build-once spatial index. What is ILC-specific here is the query core: both traversals are
// generic over struct type arguments the compiler has to specialize ahead of time — the range walk over a
// region *and* a visitor — two regions crossed with three visitors, so six instantiations that must each be
// rooted with no JIT to fall back on — and
// the nearest walk over a visitor whose bounded max-heap lives in the caller's array. Exercise the nearest,
// k-nearest, radius and rectangle families, a reference-typed payload, and the struct enumerator.
{
    var stores = new KdTree<string>(new[]
    {
        new SpatialPoint<string>(0, 0, "depot"),
        new SpatialPoint<string>(10, 0, "east"),
        new SpatialPoint<string>(0, 10, "north"),
        new SpatialPoint<string>(30, 30, "outpost"),
    });

    Check(stores.Count == 4, "KdTree build");
    Check(stores.TryFindNearest(1, 1, out var closest) && closest.Value == "depot", "KdTree nearest query");
    Check(stores.TryFindNearest(9, 1, 2, out var bounded) && bounded.Value == "east", "KdTree bounded nearest");
    Check(!stores.TryFindNearest(100, 100, 5, out _), "KdTree bounded nearest rejects a distant point");

    Check(stores.CountWithin(0, 0, 10) == 3 && stores.CountWithin(0, 0, 9) == 1, "KdTree radius is inclusive");
    Check(stores.ContainsWithin(29, 29, 2) && !stores.ContainsWithin(50, 50, 5), "KdTree radius predicate");
    Check(stores.CountInRectangle(-1, -1, 11, 11) == 3, "KdTree rectangle query");
    Check(stores.ContainsInRectangle(30, 30, 30, 30), "KdTree rectangle is closed");

    var nearest = stores.GetNearest(0, 0, 2);
    Check(nearest.Length == 2 && nearest[0].Value == "depot", "KdTree k-nearest convenience tier");

    var buffer = new SpatialPoint<string>[3];
    Check(stores.CopyNearest(0, 0, buffer) == 3 && buffer[0].Value == "depot", "KdTree k-nearest copy tier");
    Check(stores.CopyWithin(0, 0, 10, buffer) == 3, "KdTree radius copy tier");
    Check(stores.GetWithin(0, 0, 10).Length == 3 && stores.GetInRectangle(20, 20, 40, 40).Length == 1,
        "KdTree convenience tiers");

    int visited = 0;
    foreach (var point in stores) visited += point.Value!.Length;
    Check(visited == 21, "KdTree enumerates every entry");

    // A value-typed payload, so the entry layout really is specialized per instantiation.
    var sensors = new KdTree<int>(new[] { new SpatialPoint<int>(-5, -5, 1), new SpatialPoint<int>(5, 5, 2) });
    Check(sensors.TryFindNearest(4, 4, out var sensor) && sensor.Value == 2, "KdTree value-typed payload");
}

// SpatialGrid — the mutable counterpart. The ILC-specific parts are the same shared range walk generic over a
// struct region *and* a struct visitor (two regions crossed with three visitors, six instantiations rooted
// with no JIT to fall back on), plus the entry record itself: a private generic struct whose layout the
// compiler has to lay out ahead of time per instantiation, and the RuntimeHelpers.IsReferenceOrContainsReferences
// guard whose two arms ILC resolves at compile time rather than at run time. Exercise the handle-addressed
// mutations, the radius, rectangle and nearest families, a reference-typed payload, and the struct enumerator.
{
    var world = new SpatialGrid<string>(0, 0, 100, 100, 10);

    var depot = world.Add(5, 5, "depot");
    var courier = world.Add(50, 50, "courier");
    world.Add(95, 95, "outpost");

    Check(world.Count == 3, "SpatialGrid add");
    Check(world.Columns == 10 && world.Rows == 10, "SpatialGrid cell counts");
    Check(world.TryGetPoint(courier, out var read) && read.Value == "courier", "SpatialGrid handle read-back");

    world.Move(courier, 6, 6);
    Check(world.CountWithin(5, 5, 2) == 2, "SpatialGrid move relocates into the queried cell");
    Check(world.ContainsWithin(95, 95, 0) && !world.ContainsWithin(30, 30, 5), "SpatialGrid radius predicate");
    Check(world.CountInRectangle(0, 0, 10, 10) == 2, "SpatialGrid rectangle query");
    Check(world.GetWithin(5, 5, 2).Length == 2 && world.GetInRectangle(90, 90, 100, 100).Length == 1,
        "SpatialGrid convenience tiers");

    var buffer = new SpatialPoint<string>[3];
    Check(world.CopyWithin(5, 5, 2, buffer) == 2, "SpatialGrid radius copy tier");
    Check(world.CopyInRectangle(0, 0, 100, 100, buffer) == 3, "SpatialGrid rectangle copy tier");

    Check(world.TryFindNearest(40, 40, out var nearest) && nearest.Value == "courier", "SpatialGrid nearest query");
    Check(world.TryFindNearest(94, 94, 3, out var bounded) && bounded.Value == "outpost", "SpatialGrid bounded nearest");
    Check(!world.TryFindNearest(50, 50, 1, out _), "SpatialGrid bounded nearest rejects a distant point");

    world.Remove(depot);
    Check(world.Count == 2 && !world.TryGetPoint(depot, out _), "SpatialGrid remove retires its handle");

    int visited = 0;
    foreach (var point in world) visited += point.Value!.Length;
    Check(visited == 14, "SpatialGrid enumerates every live entry");

    world.Clear();
    Check(world.Count == 0 && !world.TryGetPoint(courier, out _), "SpatialGrid clear retires every handle");

    // A value-typed payload, so the entry layout really is specialized per instantiation.
    var particles = new SpatialGrid<int>(-10, -10, 10, 10, 5);
    var particle = particles.Add(-5, -5, 1);
    particles.Add(5, 5, 2);
    particles.Move(particle, 4, 4);
    Check(particles.TryFindNearest(5, 5, out var found) && found.Value == 2, "SpatialGrid value-typed payload");
    Check(particles.CountWithin(4.5, 4.5, 1) == 2, "SpatialGrid value-typed radius query");
}

// TimerWheel — the deadline container. What is ILC-specific here is the private generic Entry struct whose
// layout the compiler lays out ahead of time per instantiation, the RuntimeHelpers.IsReferenceOrContainsReferences
// guard whose two arms ILC resolves at compile time rather than at run time, and the struct enumerator over
// ScheduledTimer<T>. Exercise both scheduling shapes, handle-addressed cancellation across every level of the
// wheel, a jump that cascades and a jump that fires, both advance tiers, a reference-typed payload and a
// value-typed one.
{
    var timeouts = new TimerWheel<string>(slotsPerWheel: 4, levels: 2);

    Check(timeouts.Horizon == 16, "TimerWheel horizon");
    Check(timeouts.SlotsPerWheel == 4 && timeouts.Levels == 2, "TimerWheel geometry");

    var soon = timeouts.Schedule(2, "soon");
    var later = timeouts.Schedule(9, "later");
    timeouts.ScheduleAt(15, "last");
    timeouts.Schedule(0, "due");

    Check(timeouts.Count == 4, "TimerWheel schedule");
    Check(timeouts.TryGetDeadline(later, out long deadline) && deadline == 9, "TimerWheel handle read-back");
    Check(timeouts.Cancel(soon) && !timeouts.Cancel(soon), "TimerWheel cancel retires its handle");

    var fired = new List<string?>();
    Check(timeouts.Advance(0, fired) == 1 && fired[0] == "due", "TimerWheel fires an already-due timer");
    Check(timeouts.Advance(8, fired) == 0, "TimerWheel cascades without firing");
    Check(timeouts.Advance(9, fired) == 1 && fired[1] == "later", "TimerWheel fires after a cascade");
    Check(timeouts.CurrentTick == 9, "TimerWheel clock");

    int pending = 0;
    foreach (var timer in timeouts) pending += (int)timer.Deadline;
    Check(pending == 15, "TimerWheel enumerates every pending timer");

    Check(timeouts.Advance(15).Count == 1, "TimerWheel allocating advance tier");
    timeouts.Clear();
    Check(timeouts.Count == 0 && !timeouts.TryGetDeadline(later, out _), "TimerWheel clear retires every handle");

    // A value-typed payload, so the entry layout really is specialized per instantiation.
    var retries = new TimerWheel<int>();
    var attempt = retries.Schedule(1000, 7);
    retries.Schedule(2, 8);
    Check(retries.Advance(2).Count == 1, "TimerWheel value-typed payload");
    Check(retries.Cancel(attempt) && retries.Count == 0, "TimerWheel value-typed cancel");
}

// RTree — the build-once extent index. What is ILC-specific here is the query core: one traversal generic over
// a struct visitor, so each of the three visitors is a separate specialization the compiler has to produce
// ahead of time with no JIT to fall back on, and the build's Array.Sort over a (double[], SpatialBox<T>[]) key
// pair is itself a generic instantiation ILC has to root. Exercise both query families across all three tiers,
// a tree deep enough to descend rather than sit in one leaf, a reference-typed payload, and the enumerator.
{
    var regions = new RTree<string>(new[]
    {
        new SpatialBox<string>(0, 0, 100, 100, "world"),
        new SpatialBox<string>(0, 0, 10, 10, "quad"),
        new SpatialBox<string>(4, 4, 6, 6, "cell"),
        new SpatialBox<string>(50, 50, 60, 60, "far"),
    });

    Check(regions.Count == 4, "RTree build");
    Check(regions.TryGetBounds(out var minX, out var minY, out var maxX, out var maxY) &&
        minX == 0 && minY == 0 && maxX == 100 && maxY == 100, "RTree root bounds");

    // The nested case: three extents of very different sizes cover the same coordinate.
    Check(regions.CountAtPoint(5, 5) == 3, "RTree point query");
    Check(regions.ContainsAtPoint(55, 55) && !regions.ContainsAtPoint(-1, -1), "RTree point predicate");
    Check(regions.CountAtPoint(100, 100) == 1, "RTree edges are closed");

    Check(regions.CountOverlapping(9, 9, 51, 51) == 3, "RTree overlap query");
    Check(regions.ContainsOverlapping(10, 10, 10, 10) && !regions.ContainsOverlapping(200, 200, 300, 300),
        "RTree overlap predicate");
    Check(regions.GetOverlapping(4, 4, 6, 6).Length == 3 && regions.GetAtPoint(0, 0).Length == 2,
        "RTree convenience tiers");

    var boxBuffer = new SpatialBox<string>[4];
    Check(regions.CopyAtPoint(5, 5, boxBuffer) == 3 && regions.CopyOverlapping(0, 0, 100, 100, boxBuffer) == 4,
        "RTree copy tier");

    int covered = 0;
    foreach (var box in regions) covered += box.Value!.Length;
    Check(covered == 16, "RTree enumerates every entry");

    // A tree past the fanout, so the walk really descends levels rather than scanning one leaf, and a
    // value-typed payload so the entry layout is specialized per instantiation.
    var tiles = new SpatialBox<int>[300];
    for (int i = 0; i < tiles.Length; i++) tiles[i] = new SpatialBox<int>(i, 0, i + 1, 1, i);
    var strip = new RTree<int>(tiles);
    Check(strip.Count == 300 && strip.CountAtPoint(150.5, 0.5) == 1, "RTree multi-level descent");
    Check(strip.CountOverlapping(10, 0, 20, 1) == 12, "RTree multi-level overlap query");
}

// IntervalTree — the build-once stabbing/overlap index. What is ILC-specific here is the query core: every
// query shares one traversal that is generic over a private struct visitor, so each query shape is a separate
// specialization the compiler has to produce ahead of time, over a struct comparer that is itself a generic
// type argument. Exercise a value-typed key with the default order, a reference-typed key with a hand-written
// comparer, both query shapes across all three tiers, and the struct enumerator.
{
    var bookings = new IntervalTree<int, string>(new[]
    {
        new Interval<int, string>(0, 100, "span"),
        new Interval<int, string>(10, 20, "first"),
        new Interval<int, string>(30, 40, "second"),
    });

    Check(bookings.Count == 3 && bookings[0].Start == 0, "IntervalTree build orders entries by start");
    Check(bookings.ContainsPoint(15) && !bookings.ContainsPoint(100), "IntervalTree point query is half-open");
    Check(bookings.CountContaining(15) == 2 && bookings.CountOverlapping(30, 31) == 2, "IntervalTree counts");
    // [20, 30) meets [10, 20) and [30, 40) at their seams, so only the spanning interval overlaps it.
    Check(bookings.CountOverlapping(20, 30) == 1 && bookings.CountOverlapping(19, 21) == 2,
        "IntervalTree window query is half-open at both seams");
    Check(!bookings.Overlaps(200, 300) && bookings.Overlaps(99, 300), "IntervalTree window query");

    var buffer = new Interval<int, string>[4];
    Check(bookings.CopyOverlapping(0, 100, buffer) == 3 && buffer[1].Value == "first", "IntervalTree copy tier");
    Check(bookings.GetContaining(35)[0].Value == "span", "IntervalTree convenience tier");

    int entries = 0;
    foreach (var interval in bookings) entries++;
    Check(entries == 3, "IntervalTree enumerates every entry");

    // A reference-typed key under a hand-written struct comparer, so the traversal specializes for something
    // other than DefaultComparer<int>.
    var owners = new IntervalTree<string, int, DescendingStrings>(new[]
    {
        new Interval<string, int>("m", "d", 1),
        new Interval<string, int>("c", "a", 2),
    });

    Check(owners.CountContaining("f") == 1 && owners.Count == 2, "IntervalTree custom comparer instantiation");
}

// AncestryIndex — the build-once rooted-forest index. No generics; what ILC has to keep is the intrinsic-heavy
// query path (BitOperations.TrailingZeroCount / Log2 over the range-minimum masks, an Unsafe.Add node read) and
// the ReadOnlySpan<int> slices over the type's own preorder array. Build a forest wide enough to span several
// 64-position blocks, then exercise every query and both "different trees" answers.
{
    // A path 0 <- 1 <- ... <- 199 with a leaf hanging off every spine node, plus a separate two-node tree.
    int[] ancestryParents = new int[402];
    for (int i = 0; i < 200; i++)
    {
        ancestryParents[i] = i - 1;
        ancestryParents[200 + i] = i;
    }

    ancestryParents[400] = -1;
    ancestryParents[401] = 400;
    var ancestry = new AncestryIndex(ancestryParents);

    Check(ancestry.Count == 402 && ancestry.RootCount == 2 && ancestry.Height == 201, "AncestryIndex shape");
    Check(ancestry.IsAncestor(3, 399) && !ancestry.IsAncestor(399, 3), "AncestryIndex.IsAncestor");
    Check(ancestry.LowestCommonAncestor(210, 390) == 10, "AncestryIndex LCA across blocks");
    Check(ancestry.LowestCommonAncestor(5, 401) == -1 && ancestry.Distance(5, 401) == -1,
        "AncestryIndex different trees");
    Check(ancestry.Distance(210, 390) == 182, "AncestryIndex.Distance");
    Check(ancestry.GetAncestor(199, 150) == 49 && ancestry.GetRoot(399) == 0, "AncestryIndex level ancestor");
    Check(ancestry.GetSubtree(198).Length == 4 && ancestry.GetSubtreeSize(401) == 1, "AncestryIndex subtree span");
    Check(ancestry.Preorder[ancestry.GetPreorderIndex(250)] == 250, "AncestryIndex preorder position");
    Check(ancestry.MemoryUsageInBytes > 0, "AncestryIndex memory usage");
}

// CompressedGraph — the build-once CSR graph. What is ILC-specific here is less the generics (there are none)
// than the memory shapes: Neighbors hands back a ReadOnlySpan<int> over the type's own field, both traversals
// rent from ArrayPool<T>.Shared and return, and the build path runs MemoryExtensions.Sort and BinarySearch over
// int spans — all four are intrinsic-heavy and none has a JIT to fall back on. Exercise the adjacency surface,
// the transpose, both traversal tiers, the cyclic rejection and the enumerator.
{
    // 0 -> 1 -> 4, 0 -> 3 -> 4, with vertex 2 isolated and one duplicate edge to collapse.
    var builds = new CompressedGraph(5, new[]
    {
        new GraphEdge(0, 3),
        new GraphEdge(0, 1),
        new GraphEdge(0, 1),
        new GraphEdge(1, 4),
        new GraphEdge(3, 4),
    });

    Check(builds.VertexCount == 5 && builds.EdgeCount == 4, "CompressedGraph build collapses duplicates");

    ReadOnlySpan<int> roots = builds.Neighbors(0);
    Check(roots.Length == 2 && roots[0] == 1 && roots[1] == 3, "CompressedGraph neighbours are a sorted span");
    Check(builds.Degree(2) == 0 && builds.Neighbors(2).IsEmpty, "CompressedGraph isolated vertex");
    Check(builds.ContainsEdge(0, 1) && !builds.ContainsEdge(1, 0) && !builds.ContainsEdge(0, 4),
        "CompressedGraph edge lookup is directed");

    var reversed = builds.Reverse();
    Check(reversed.Degree(4) == 2 && reversed.Neighbors(4)[0] == 1, "CompressedGraph transpose");

    var order = new int[5];
    Check(builds.CopyBreadthFirstOrder(0, order) == 4 && order[0] == 0 && order[3] == 4,
        "CompressedGraph breadth-first copy tier");
    Check(builds.GetBreadthFirstOrder(2).Length == 1, "CompressedGraph breadth-first convenience tier");

    Check(builds.TryCopyTopologicalOrder(order) && order[0] == 0 && order[4] == 4,
        "CompressedGraph topological copy tier");
    Check(builds.TryGetTopologicalOrder(out var topological) && topological.Length == 5,
        "CompressedGraph topological convenience tier");

    var cyclic = new CompressedGraph(2, new[] { new GraphEdge(0, 1), new GraphEdge(1, 0) });
    Check(!cyclic.TryGetTopologicalOrder(out var none) && none.Length == 0, "CompressedGraph rejects a cycle");

    int edges = 0;
    foreach (var edge in builds) edges += edge.Source + edge.Target;
    Check(edges == 16, "CompressedGraph enumerates every edge");

    // A graph past one word of the traversal's visited bitmap, so the word indexing is exercised rather than
    // masked away by a small vertex count.
    var chain = new GraphEdge[199];
    for (int i = 0; i < chain.Length; i++) chain[i] = new GraphEdge(i, i + 1);
    var path = new CompressedGraph(200, chain);
    Check(path.GetBreadthFirstOrder(0).Length == 200, "CompressedGraph traversal crosses bitmap words");
}

// IncrementalTopologicalOrder — the mutable DAG that keeps its order as edges arrive. No generics; what is
// ILC-specific is the span surface (Order, Successors and Predecessors are ReadOnlySpan<int> views over the
// type's own arrays) and MemoryExtensions.Sort / Contains / IndexOf over int spans on the reordering and
// duplicate paths. Exercise the in-order fast path, a reordering insertion, the cycle rejection, removal and
// vertex growth.
{
    var steps = new IncrementalTopologicalOrder(4);
    Check(steps.TryAddEdge(2, 0), "IncrementalTopologicalOrder reorders on a disagreeing edge");
    Check(steps.TryAddEdge(0, 3), "IncrementalTopologicalOrder accepts an in-order edge");
    Check(!steps.TryAddEdge(3, 2), "IncrementalTopologicalOrder rejects a cycle-closing edge");
    Check(steps.Order.SequenceEqual(new[] { 2, 1, 0, 3 }) && steps.PositionOf(0) == 2,
        "IncrementalTopologicalOrder order and positions");
    Check(steps.Successors(2)[0] == 0 && steps.Predecessors(3)[0] == 0 && steps.ContainsEdge(0, 3),
        "IncrementalTopologicalOrder adjacency spans");
    Check(steps.RemoveEdge(0, 3) && steps.TryAddEdge(3, 2) && steps.EdgeCount == 2,
        "IncrementalTopologicalOrder removal breaks the cycle");
    int added = steps.AddVertex();
    Check(added == 4 && steps.PositionOf(added) == 4, "IncrementalTopologicalOrder AddVertex appends");
}

// RangeMap — the mutable coalescing interval map. It closes BTreeDictionary over a private struct value it
// defines itself, so the tree instantiation it roots is one no other section reaches; exercise the split at
// both edges, the equal-neighbour merge, the no-op write, both enumerators and a custom comparer.
{
    var owners = new RangeMap<int, string>();
    owners.Set(0, 100, "shard-a");
    owners.Set(40, 60, "shard-b");
    Check(owners.Count == 3 && owners[39] == "shard-a" && owners[40] == "shard-b" && owners[60] == "shard-a",
        "RangeMap assignment splits the straddled range");

    owners.Set(60, 80, "shard-b");
    Check(owners.Count == 3 && owners.TryGetRange(70, out var run) && run.Start == 40 && run.End == 80,
        "RangeMap merges equal neighbours");

    var live = owners.GetEnumerator();
    owners.Set(45, 50, "shard-b");
    Check(live.MoveNext() && live.Current.Start == 0, "RangeMap no-op write keeps enumerators valid");

    Check(owners.Remove(90, 200) && !owners.ContainsKey(95) && !owners.Overlaps(100, 200),
        "RangeMap removal trims the straddler");

    int overlapping = 0;
    foreach (var range in owners.EnumerateOverlapping(30, 85)) overlapping += range.End - range.Start;
    Check(overlapping == 90, "RangeMap overlap walk reports ranges whole");

    var calendar = new RangeMap<string, int, DescendingStrings>(
        new[] { new Interval<string, int>("z", "m", 1), new Interval<string, int>("m", "a", 2) }, default);
    Check(calendar.Count == 2 && calendar["q"] == 1 && calendar["c"] == 2 && !calendar.ContainsKey("a"),
        "RangeMap custom comparer instantiation");

    var seeded = new RangeMap<int, string>(
        new[] { new Interval<int, string>(0, 10, "hot"), new Interval<int, string>(10, 20, "HOT") },
        StringComparer.OrdinalIgnoreCase);
    Check(seeded.Count == 1 && seeded[15] == "HOT", "RangeMap seeded value comparer merges equal neighbours");
}

// SuffixArray — the build-once text index. What is ILC-specific here is the memory shape rather than any
// generic: the build rents five int[] scratch buffers from ArrayPool<T>.Shared and returns them, ranks the
// opening symbols through MemoryExtensions.Sort(Span<int>, Span<int>), and every query is a binary search
// whose comparison is MemoryExtensions.SequenceCompareTo over char spans — all intrinsic-heavy paths with no
// JIT to fall back on. Exercise the build, every query tier, the zero-copy slice and the LCP-derived repeat.
{
    var index = new SuffixArray("the cat sat on the mat");

    Check(index.Length == 22, "SuffixArray holds the text length");
    Check(index.CountOccurrences("at") == 3, "SuffixArray counts every occurrence");
    Check(index.IndexOf("the") == 0 && index.IndexOf("mat") == 19, "SuffixArray finds the first occurrence");
    Check(index.Contains("cat") && !index.Contains("dog"), "SuffixArray membership");
    Check(index.IndexOf("dog") == -1, "SuffixArray reports an absent pattern");

    var positions = index.GetOccurrences("at");
    Check(positions.Length == 3 && positions[0] == 5 && positions[2] == 20, "SuffixArray ascending occurrences");

    Check(index.TryGetOccurrences("the", out var slice) && slice.Length == 2, "SuffixArray zero-copy slice");

    var buffer = new int[3];
    Check(index.CopyOccurrences("at", buffer) == 3 && buffer[1] == 9, "SuffixArray copy tier");

    Check(index.TryGetLongestRepeatedSubstring(out var start, out var length) && length == 4 &&
        index.Text.Slice(start, length).ToString() == "the ", "SuffixArray longest repeat");

    var ranks = 0;
    foreach (var position in index) ranks += position;
    Check(ranks == 231, "SuffixArray enumerates every rank");

    // A text of one repeated character drives the maximum number of prefix-doubling rounds, and one long
    // enough that the counting sort works over a rank range a short case never reaches.
    var repeated = new SuffixArray(new string('a', 5000));
    Check(repeated.Suffixes[0] == 4999 && repeated.LongestCommonPrefixes[4999] == 4999,
        "SuffixArray build over a degenerate text");
    Check(repeated.CountOccurrences("aaaa") == 4997, "SuffixArray counts over a degenerate text");
}

// AhoCorasick — the build-once multi-pattern automaton. What is ILC-specific here is again the memory shape:
// the build rents four scratch arrays from ArrayPool<T>.Shared for the trie it flattens away and returns them,
// and the scan is a binary search over a compressed row per character with no JIT to fall back on. The
// ref-struct match enumerator is worth pinning too, since it is the tier a caller on a hot path uses and it is
// the one place the automaton's state is carried across a call boundary. Exercise the build, every query tier,
// the overlapping-match case the failure links exist for, and a depth the short case never reaches.
{
    var automaton = new AhoCorasick(["he", "she", "his", "hers"]);

    Check(automaton.Count == 4 && automaton.StateCount == 10, "AhoCorasick shares the states of a common prefix");
    Check(automaton[1] == "she", "AhoCorasick resolves a pattern id");
    Check(automaton.ContainsAny("ushers") && !automaton.ContainsAny("nothing to see"), "AhoCorasick membership");
    Check(automaton.CountMatches("ushers") == 3, "AhoCorasick counts overlapping matches");

    Check(automaton.TryFindFirst("ushers", out var first) && first.Start == 1 && first.Length == 3,
        "AhoCorasick finds the first match");
    Check(!automaton.TryFindFirst("nothing to see", out _), "AhoCorasick reports an absent pattern set");

    var all = automaton.FindAll("ushers");
    Check(all.Length == 3 && all[0].Start == 1 && all[1].Start == 2 && all[2].Start == 2,
        "AhoCorasick reports every overlapping match");

    var matches = new PatternMatch[3];
    Check(automaton.CopyMatches("ushers", matches) == 3 && matches[2].Length == 4, "AhoCorasick copy tier");

    var enumerated = 0;
    foreach (var match in automaton.EnumerateMatches("ushers and his and hers"))
        enumerated += match.Length;
    Check(enumerated == 18, "AhoCorasick enumerates every match");

    var patterns = 0;
    foreach (var pattern in automaton) patterns += pattern.Length;
    Check(patterns == 12, "AhoCorasick enumerates every pattern");

    // A thousand patterns over a two-letter alphabet: the trie is deep, the failure links climb many levels,
    // and the flattening's scratch is well past what a small case rents.
    var deep = new string[1000];
    for (int i = 0; i < deep.Length; i++)
        deep[i] = new string('a', 1 + (i % 40)) + new string('b', 1 + (i % 7));

    var wide = new AhoCorasick(deep);
    Check(wide.Count == 280, "AhoCorasick collapses the repeated patterns of a generated set");
    Check(wide.ContainsAny(new string('a', 100) + "b"), "AhoCorasick matches deep into a degenerate text");
}

// EditDistanceIndex — the build-once symmetric-delete index. What is ILC-specific here is the generic
// variant walk: the build and every query drive one recursive method constrained over a private struct
// visitor, so ILC has to compile a separate instantiation for the posting sink and for the candidate buffer,
// and the candidate buffer re-enters the index through a ref to itself. The build and the queries also rent
// scratch from ArrayPool<T>.Shared once a word passes the stack limit, and the verifier rents its row there
// too. Exercise the build, every query tier with its documented order, the duplicate collapse, and a word
// long enough to take the pooled path on both sides.
{
    var index = new EditDistanceIndex(["apple", "apply", "ample", "maple", "angle", "apple"], maxDistance: 2);

    Check(index.Count == 5 && index.MaxDistance == 2, "EditDistanceIndex collapses a duplicate word");
    Check(index[3] == "maple" && index.Words[4] == "angle", "EditDistanceIndex resolves a word id");
    Check(index.PostingCount == 72, "EditDistanceIndex posts every distinct deletion variant");
    Check(!index.ContainsWithin("appel", 1) && index.ContainsWithin("appel", 2),
        "EditDistanceIndex counts a transposition as two edits");
    Check(index.CountWithin("aple", 1) == 3 && index.CountWithin("aple", 2) == 5, "EditDistanceIndex counts matches");

    Check(index.TryFindNearest("appl", 2, out var nearest) && nearest == new FuzzyMatch(0, 1),
        "EditDistanceIndex breaks a nearest tie toward the lowest id");
    Check(!index.TryFindNearest("zzzzzz", 2, out _), "EditDistanceIndex reports no word within the distance");

    var all = index.FindWithin("aple", 2);
    Check(all.Length == 5 && all[0] == new FuzzyMatch(0, 1) && all[2] == new FuzzyMatch(3, 1) &&
        all[3] == new FuzzyMatch(1, 2) && all[4] == new FuzzyMatch(4, 2),
        "EditDistanceIndex orders matches by distance, then id");

    var closest = new FuzzyMatch[3];
    Check(index.CopyWithin("aple", 2, closest, 1) == 2 && closest[1] == all[0] && closest[2] == all[1],
        "EditDistanceIndex copy tier keeps the closest matches");

    var letters = 0;
    foreach (var word in index) letters += word.Length;
    Check(letters == 25, "EditDistanceIndex enumerates every word");

    // A 300-character word is past the 256-character stack limit, so the build's variant walk rents its
    // scratch; the query is the word shifted by one place, which leaves no common prefix or suffix to strip
    // and so makes the verifier rent its row as well.
    string longWord = string.Concat(Enumerable.Repeat("ab", 150));
    var wide = new EditDistanceIndex([longWord, "ab", "ba"], maxDistance: 2);
    Check(wide.TryFindNearest("b" + longWord[..^1], 2, out var shifted) && shifted == new FuzzyMatch(0, 2),
        "EditDistanceIndex verifies a word past the stack limit");
}

// SequenceDiff (#767) — a minimal edit script between two spans. Generic over the element and the hasher, so ILC needs
// an instantiation per pair; exercise a reference and a value element, the direct search, and an input different
// enough to reach the hashed path with its bit matrix.
{
    string[] before = ["a", "b", "c", "d"];
    string[] after = ["a", "x", "c", "d", "e"];
    SequenceChange[] changes = SequenceDiff.Compute<string>(before, after);
    Check(changes.Length == 2 && changes[0] == new SequenceChange(1, 1, 1, 1) && changes[1] == new SequenceChange(4, 0, 4, 1),
        "SequenceDiff reports a replacement and an insertion");

    int[] odd = Enumerable.Range(0, 400).Select(i => 2 * i + 1).ToArray();
    int[] sparse = Enumerable.Range(0, 400).Select(i => i % 8 == 0 ? 2 * i + 1 : -i).ToArray();
    int touched = 0;
    foreach (SequenceChange change in SequenceDiff.Compute(odd, sparse, default(Int32WangNaiveHasher)))
        touched += change.FirstLength + change.SecondLength;
    Check(touched == 700, "SequenceDiff is minimal on the hashed path");
}

// Rope — the mutable text tree. What is ILC-specific here is the node graph plus the two struct enumerators:
// a rope is a class-per-node structure whose leaves each own a char[], and its chunk enumerator hands out
// ReadOnlySpan<char> slices over those buffers, which is the shape a trimmed, JIT-less runtime is most likely
// to get wrong. Exercise the balanced build, the allocation-free in-leaf edit, the paths that split and
// collapse leaves, the AVL split and join, both enumerators, and the automatic defragmenting rebuild.
{
    var document = new Rope("It was the best of times, it was the worst of times.");

    Check(document.Length == 52, "Rope holds the text length");
    Check(document[7] == 't' && document[document.Length - 1] == '.', "Rope indexes by descent");

    document.Insert(11, "very ");
    Check(document.ToString().StartsWith("It was the very best", StringComparison.Ordinal),
        "Rope inserts in the middle");

    document.Remove(0, 7);
    Check(document.ToString().StartsWith("the very best", StringComparison.Ordinal), "Rope removes a prefix");

    document[0] = 'T';
    Check(document[0] == 'T', "Rope assigns through the indexer");

    Check(document.IndexOf('v') == 4 && document.IndexOf('z') == -1, "Rope scans its leaves for a character");
    Check(document.ToString(4, 4) == "very", "Rope materializes a range");

    var buffer = new char[4];
    document.CopyTo(4, buffer, 4);
    Check(new string(buffer) == "very", "Rope copies a range into a span");

    // Split and join: the two operations nothing in the BCL has, and the ones that exercise the AVL machinery
    // rather than a single leaf memmove. AppendAndClear moves, so the source is left empty.
    var before = document.ToString();
    var tail = document.Split(9);
    Check(document.Length == 9 && tail.Length == before.Length - 9, "Rope splits in O(log n)");

    document.AppendAndClear(tail);
    Check(tail.Length == 0 && document.ToString() == before, "Rope rejoins and empties the source");

    // 4549 is the sum of the code units of "The very best of times, it was the worst of times." — the text
    // after all four edits above, including the indexer's 't' -> 'T', which is worth 32 less than the
    // unmutated string's 4581. Spelled out because a bare total invites being re-derived from the wrong
    // intermediate state.
    var characters = 0;
    foreach (var c in document) characters += c;
    Check(characters == 4549, "Rope enumerates every character");
    Check(characters == document.ToString().Sum(c => c), "Rope enumeration agrees with materialization");

    var chunked = 0;
    foreach (var chunk in document.GetChunks()) chunked += chunk.Length;
    Check(chunked == document.Length, "Rope enumerates its runs as spans");

    // A tiny chunk size over a long text: leaves overflow and split on almost every edit, the tree runs many
    // levels deep, and the automatic rebuild that undoes the fragmentation fires repeatedly.
    var fragmented = new Rope(new string('a', 4000), Rope.MinChunkSize);
    for (var i = 0; i < 500; i++)
        fragmented.Insert(i * 3, "bc");

    Check(fragmented.Length == 5000, "Rope survives a long run of splitting edits");
    Check(fragmented.Depth <= 40, "Rope stays balanced under a long run of edits");

    fragmented.TrimExcess();
    var fill = Rope.MinChunkSize - (Rope.MinChunkSize / 4);
    Check(fragmented.LeafCount == (5000 + fill - 1) / fill, "Rope compacts its leaves on TrimExcess");

    fragmented.Remove(0, fragmented.Length);
    Check(fragmented.Length == 0 && fragmented.LeafCount == 0, "Rope releases its tree when emptied");
}

// BTreeDictionary / BTreeSet — the ordered collections. Two things are worth pinning under ILC here:
// the struct-comparer generic (DefaultComparer<T> plus a hand-written one, so the constrained
// IComparer<T> calls specialize per comparer), and the [InlineArray] traversal buffers behind the
// enumerators, which are the only inline arrays in the library. Exercise the split path (well past a
// node's 31 keys), the rebalancing remove path, the ordered surface, and both enumerators.
{
    var map = new BTreeDictionary<int, int>();
    for (int i = 999; i >= 0; i--) map.Add(i, i * 2);
    Check(map.Count == 1000 && map[500] == 1000, "BTreeDictionary bulk add across splits");
    Check(map.Min.Key == 0 && map.Max.Key == 999, "BTreeDictionary min/max");
    Check(map.TryGetLowerBound(500, out var lb) && lb.Key == 500, "BTreeDictionary lower bound");
    Check(map.TryGetUpperBound(500, out var ub) && ub.Key == 501, "BTreeDictionary upper bound");

    var scanned = 0;
    foreach (var entry in map.EnumerateRange(100, 150)) scanned++;
    Check(scanned == 50, "BTreeDictionary range scan");

    var ordered = 0;
    var previous = int.MinValue;
    foreach (var entry in map)
    {
        Check(entry.Key > previous, "BTreeDictionary enumerates in ascending key order");
        previous = entry.Key;
        ordered++;
    }

    Check(ordered == 1000, "BTreeDictionary full enumeration");

    for (int i = 0; i < 1000; i += 2) Check(map.Remove(i, out var removed) && removed == i * 2, "BTreeDictionary remove with rebalancing");
    Check(map.Count == 500 && map.Min.Key == 1, "BTreeDictionary state after removals");

    IDictionary<int, int> asDictionary = map;
    Check(asDictionary.Keys.Count == 500 && asDictionary.Values.Count == 500, "BTreeDictionary IDictionary views");

    var set = new BTreeSet<int>(Enumerable.Range(0, 1000).Reverse());
    Check(set.Count == 1000 && set.Min == 0 && set.Max == 999, "BTreeSet source ctor across splits");
    Check(!set.TryAdd(10) && set.Remove(10) && !set.Contains(10), "BTreeSet duplicate + remove");
    var inRange = 0;
    foreach (int item in set.EnumerateRange(200, 260)) inRange++;
    Check(inRange == 60, "BTreeSet range scan");
    ((ISet<int>)set).IntersectWith(new[] { 1, 2, 3, 5000 });
    Check(set.Count == 3 && set.Max == 3, "BTreeSet ISet<int> intersect");

    // A hand-written struct comparer: a second closed generic instantiation for ILC to compile.
    var descending = new BTreeSet<int, DescendingIntComparer>();
    for (int i = 0; i < 100; i++) descending.Add(i);
    Check(descending.Min == 99 && descending.Max == 0, "BTreeSet custom struct comparer order");
}

// RankedSet — the order-statistics set. The rank surface is what ILC has to get right here: the Fenwick
// descent and the bucket splits and merges behind it, over a set large enough to have several buckets.
{
    var ranked = new RankedSet<int>(Enumerable.Range(0, 1500).Reverse());
    Check(ranked.Count == 1500 && ranked.Min == 0 && ranked.Max == 1499, "RankedSet source ctor across splits");
    Check(ranked[0] == 0 && ranked[749] == 749 && ranked[1499] == 1499, "RankedSet select by rank");
    Check(ranked.IndexOf(1234) == 1234 && ranked.IndexOf(5000) == -1, "RankedSet rank of an element");
    Check(ranked.CountLessThan(700) == 700 && ranked.CountLessThanOrEqual(700) == 701, "RankedSet counts");

    ranked.RemoveAt(0);
    Check(ranked.Count == 1499 && ranked.Min == 1 && ranked[0] == 1, "RankedSet remove by rank");
    Check(!ranked.TryAdd(10) && ranked.Remove(10) && !ranked.Contains(10), "RankedSet duplicate + remove");

    var inRange = 0;
    foreach (int item in ranked.EnumerateRange(200, 260)) inRange++;
    Check(inRange == 60, "RankedSet range scan");

    ((ISet<int>)ranked).IntersectWith(new[] { 1, 2, 3, 5000 });
    Check(ranked.Count == 3 && ranked.Max == 3 && ranked.IndexOf(3) == 2, "RankedSet ISet<int> intersect");

    // The set is now three elements in buckets sized for 1,500, which is what TrimExcess is for.
    ranked.TrimExcess();
    Check(ranked.Count == 3 && ranked[0] == 1 && ranked[2] == 3 && ranked.IndexOf(2) == 1, "RankedSet TrimExcess");

    // The same second instantiation for ILC to compile, through a hand-written struct comparer.
    var descendingRanked = new RankedSet<int, DescendingIntComparer>();
    for (int i = 0; i < 100; i++) descendingRanked.Add(i);
    Check(descendingRanked[0] == 99 && descendingRanked.IndexOf(0) == 99, "RankedSet custom struct comparer order");
}

// RankedDictionary — RankedSet's layout with a value array beside each bucket. What ILC has to get right on
// top of the rank surface is the two parallel memmoves: every split, merge and TrimExcess must move a value
// with its key, so each check below reads the value at a rank, not only the key.
{
    var board = new RankedDictionary<int, string>();
    for (int i = 1499; i >= 0; i--) board.Add(i, "p" + i);
    Check(board.Count == 1500 && board.Min.Key == 0 && board.Max.Value == "p1499", "RankedDictionary fill across splits");
    Check(board.GetKeyAtIndex(749) == 749 && board.GetValueAtIndex(749) == "p749", "RankedDictionary select by rank");
    Check(board.IndexOfKey(1234) == 1234 && board.IndexOfKey(5000) == -1, "RankedDictionary rank of a key");
    Check(board.CountLessThan(700) == 700 && board.CountLessThanOrEqual(700) == 701, "RankedDictionary counts");

    board.SetValueAtIndex(10, "ten");
    board[11] = "eleven";
    Check(board[10] == "ten" && board.GetEntryAtIndex(11).Value == "eleven", "RankedDictionary overwrite in place");

    board.RemoveAt(0);
    Check(board.Count == 1499 && board.GetEntryAtIndex(0).Key == 1, "RankedDictionary remove by rank");
    Check(board.Remove(20, out string? gone) && gone == "p20" && !board.ContainsKey(20), "RankedDictionary remove with value");

    var inRange = 0;
    foreach (var entry in board.EnumerateRange(200, 260)) inRange++;
    Check(inRange == 60, "RankedDictionary range scan");

    for (int i = 0; i < 1500; i++)
        if (i % 500 != 0) board.Remove(i);
    board.TrimExcess();
    Check(board.Count == 2 && board.GetValueAtIndex(1) == "p1000", "RankedDictionary TrimExcess");

    var descendingBoard = new RankedDictionary<int, int, DescendingIntComparer>();
    for (int i = 0; i < 100; i++) descendingBoard.Add(i, -i);
    Check(descendingBoard.GetKeyAtIndex(0) == 99 && descendingBoard.GetValueAtIndex(99) == 0, "RankedDictionary custom struct comparer order");
}

// RankedMultiSet — RankedSet's layout with duplicates kept. A run of equal values spanning several buckets
// is what ILC has to get right here: the lower- and upper-bound descents, and the per-bucket run removal.
{
    var multi = new RankedMultiSet<int>(Enumerable.Range(0, 1500).Select(i => i / 3));
    Check(multi.Count == 1500 && multi.Min == 0 && multi.Max == 499, "RankedMultiSet source ctor keeps duplicates");
    Check(multi[0] == 0 && multi[2] == 0 && multi[3] == 1 && multi[1499] == 499, "RankedMultiSet select by rank");
    Check(multi.CountOf(250) == 3 && multi.IndexOf(250) == 750 && multi.LastIndexOf(250) == 752, "RankedMultiSet run of copies");
    Check(multi.CountLessThan(250) == 750 && multi.CountLessThanOrEqual(250) == 753, "RankedMultiSet counts");

    for (int i = 0; i < 1000; i++) multi.Add(100);
    Check(multi.CountOf(100) == 1003 && multi.IndexOf(101) == 1303, "RankedMultiSet run across buckets");
    Check(multi.Remove(100) && multi.CountOf(100) == 1002, "RankedMultiSet remove one copy");
    Check(multi.RemoveAll(100) == 1002 && !multi.Contains(100) && multi.Count == 1497, "RankedMultiSet remove every copy");

    var inRange = 0;
    foreach (int item in multi.EnumerateRange(10, 20)) inRange++;
    Check(inRange == 30, "RankedMultiSet range scan");

    multi.TrimExcess();
    Check(multi.Count == 1497 && multi[1496] == 499, "RankedMultiSet TrimExcess");

    // A second instantiation through a hand-written struct comparer; equal elements keep arrival order.
    var descendingMulti = new RankedMultiSet<int, DescendingIntComparer>();
    for (int i = 0; i < 100; i++) descendingMulti.Add(i % 10);
    Check(descendingMulti[0] == 9 && descendingMulti.CountOf(0) == 10 && descendingMulti.IndexOf(0) == 90,
        "RankedMultiSet custom struct comparer order");
}

// SmallDictionary — flat-array, linear-scan dictionary (default key inline, no
// hasher). Exercise the indexer, TryAdd/Add, TryGetValue, Remove, the swap-remove
// path, the inline default/zero key, and the struct enumerator.
{
    var d = new SmallDictionary<int, int>();
    d[42] = 1;
    d[42]++;
    Check(d.TryAdd(7, 100), "SmallDictionary.TryAdd new key");
    Check(!d.TryAdd(7, 999), "SmallDictionary.TryAdd duplicate");
    d.Add(8, 200);
    d[0] = 99; // zero key is an ordinary inline entry, not a sentinel
    Check(d.TryGetValue(42, out var v) && v == 2, "SmallDictionary indexer round-trip");
    Check(d[0] == 99, "SmallDictionary zero-key round-trip");
    Check(d.Remove(7), "SmallDictionary.Remove");
    var sum = 0;
    foreach (var kvp in d) sum += kvp.Value;
    Check(sum == 2 + 200 + 99, "SmallDictionary enumeration");
    Check(d.Count == 3, "SmallDictionary count");

    var byStr = new SmallDictionary<string, int>(new[]
    {
        new KeyValuePair<string, int>("a", 1),
        new KeyValuePair<string, int>("b", 2),
    });
    byStr[null!] = 99; // null key is an ordinary inline entry
    Check(byStr["a"] == 1 && byStr[null!] == 99 && byStr.Count == 3,
        "SmallDictionary<string, int> IEnumerable ctor + null key");
}

// SmallSet — flat-array, linear-scan set, the set-shaped sibling of the dictionary above. It takes no
// hasher type parameter, so its instantiation is closed over T alone and every membership test is an
// EqualityComparer<T>.Default walk with no hash narrowing the candidates first — the devirtualization
// ILC has to do for itself rather than read off a struct type argument. Exercise Add/TryAdd/Contains/
// Remove, the swap-remove that reorders the tail, the inline default/zero element, the single-copy
// growth, and the struct enumerator.
{
    var s = new SmallSet<int>();
    s.Add(1);
    Check(s.TryAdd(2), "SmallSet.TryAdd new");
    Check(!s.TryAdd(1), "SmallSet.TryAdd duplicate");
    s.Add(0); // zero is an ordinary inline entry, not a sentinel
    Check(s.Contains(0) && s.Contains(1), "SmallSet.Contains");
    Check(s.Remove(1) && !s.Contains(1), "SmallSet.Remove (swap-remove)");
    var sum = 0;
    foreach (var e in s) sum += e;
    Check(sum == 2 && s.Count == 2, "SmallSet enumeration after swap-remove");

    // Past the default capacity, so the Array.Resize growth path is compiled too.
    var grow = new SmallSet<int>(capacity: 4);
    for (int i = 1; i <= 64; i++) grow.Add(i);
    Check(grow.Count == 64 && grow.EnsureCapacity(128) >= 128, "SmallSet growth + EnsureCapacity");
    grow.TrimExcess();
    Check(grow.Count == 64 && grow.Contains(64), "SmallSet.TrimExcess");

    var words = new SmallSet<string>(new[] { "alice", "bob", "alice" });
    words.Add(null!); // null is an ordinary inline entry
    Check(words.Count == 3 && words.Contains(null!), "SmallSet<string> IEnumerable ctor + null element");
    Check(((IReadOnlySet<string>)words).Overlaps(new[] { "bob" }), "SmallSet IReadOnlySet<T>");
}

// Trie — ordered prefix tree over string keys. The only collection that walks a key character by
// character instead of hashing it, and the only one whose surface mixes an allocation-free struct
// enumerator with compiler-generated iterators (GetByPrefix / GetKeysWithPrefix / Keys / Values), so
// the AOT publish must compile both traversal shapes. Exercise the indexer / Add / TryAdd /
// TryGetValue, the empty-string key stored on the root, GetByPrefix (ascending order, and the
// O(prefix + matches) contract — it descends to the prefix node and walks only that subtree, never
// the whole trie), TryGetLongestPrefix, Remove with bottom-up pruning, ordered enumeration, and the
// IReadOnlyDictionary<string, TValue?> surface.
{
    var trie = new Trie<int>(new[]
    {
        new KeyValuePair<string, int>("car", 3),
        new KeyValuePair<string, int>("cart", 4),
        new KeyValuePair<string, int>("cat", 5),
        new KeyValuePair<string, int>("dog", 6),
    });
    trie[""] = 0; // the empty string is a valid key, held on the root node
    Check(trie.Count == 5 && trie["cart"] == 4 && trie[""] == 0, "Trie bulk-load ctor + empty-string key");
    Check(trie.TryAdd("care", 40), "Trie.TryAdd new key");
    Check(!trie.TryAdd("care", 99) && trie["care"] == 40, "Trie.TryAdd duplicate leaves the value");
    trie.Add("dot", 7);
    Check(trie.TryGetValue("cat", out int cat) && cat == 5, "Trie.TryGetValue");
    Check(!trie.TryGetValue("ca", out _), "Trie interior node is not a key");
    Check(trie.ContainsKey("dog") && !trie.ContainsKey("do"), "Trie.ContainsKey");
    Check(trie.ContainsPrefix("ca") && !trie.ContainsPrefix("z"), "Trie.ContainsPrefix");

    // GetByPrefix descends to the prefix node and yields only that subtree, in ascending ordinal order.
    var prefixed = new List<string>();
    foreach (var kvp in trie.GetByPrefix("car")) prefixed.Add(kvp.Key);
    Check(prefixed.Count == 3 && prefixed[0] == "car" && prefixed[1] == "care" && prefixed[2] == "cart",
        "Trie.GetByPrefix ordered subtree walk");
    Check(!trie.GetByPrefix("zz").Any(), "Trie.GetByPrefix on a missing prefix yields nothing");

    var keys = new List<string>(trie.GetKeysWithPrefix("do"));
    Check(keys.Count == 2 && keys[0] == "dog" && keys[1] == "dot", "Trie.GetKeysWithPrefix");

    // Longest stored key that is a prefix of the query — the routing-table shape.
    Check(trie.TryGetLongestPrefix("cartoon", out string? longest, out int longestValue)
        && longest == "cart" && longestValue == 4, "Trie.TryGetLongestPrefix interior match");
    Check(trie.TryGetLongestPrefix("cat", out string? exact, out _) && exact == "cat",
        "Trie.TryGetLongestPrefix exact match");
    Check(trie.TryGetLongestPrefix("zzz", out string? rootKey, out int rootValue)
        && rootKey!.Length == 0 && rootValue == 0, "Trie.TryGetLongestPrefix falls back to the empty key");

    // Remove prunes the nodes that no longer lead to a key, leaving siblings and prefixes intact.
    Check(trie.Remove("cart", out int removed) && removed == 4, "Trie.Remove out value");
    Check(!trie.ContainsKey("cart") && trie["car"] == 3 && trie["care"] == 40,
        "Trie.Remove prunes without disturbing siblings");
    Check(!trie.Remove("cart"), "Trie.Remove absent key");

    // The struct enumerator yields every entry in ascending ordinal key order.
    var ordered = new List<string>();
    foreach (var kvp in trie) ordered.Add(kvp.Key);
    bool ascending = ordered.Count == trie.Count;
    for (int i = 1; i < ordered.Count; i++)
        ascending &= string.CompareOrdinal(ordered[i - 1], ordered[i]) < 0;
    Check(ascending, "Trie struct enumerator yields every entry in ascending ordinal key order");

    // IReadOnlyDictionary<string, TValue?> conformance. The interface indexer is implemented
    // explicitly (its getter is nullable-valued), so it is reachable only through the interface.
    IReadOnlyDictionary<string, int> view = trie;
    Check(view.Count == trie.Count && view["cat"] == 5 && view.ContainsKey("dog"),
        "Trie IReadOnlyDictionary indexer + ContainsKey");
    Check(view.TryGetValue("care", out int viaInterface) && viaInterface == 40,
        "Trie IReadOnlyDictionary TryGetValue");
    Check(view.Keys.Count() == view.Count && view.Values.Sum() == 0 + 3 + 40 + 5 + 6 + 7,
        "Trie IReadOnlyDictionary Keys/Values");
    int boxed = 0;
    foreach (var _ in (IEnumerable<KeyValuePair<string, int>>)trie) boxed++;
    Check(boxed == trie.Count, "Trie boxed IEnumerable enumeration");

    // A reference-type TValue and a larger build, so the AOT publish compiles a second generic
    // instantiation plus the child-array growth and the Clear path.
    var wide = new Trie<string>();
    for (int i = 0; i < 500; i++) wide[$"key{i:D3}"] = $"v{i}";
    Check(wide.Count == 500 && wide["key499"] == "v499", "Trie<string> build at scale");
    Check(wide.GetKeysWithPrefix("key1").Count() == 100, "Trie<string> prefix slice at scale");
    wide.Clear();
    Check(wide.Count == 0 && !wide.ContainsPrefix("key"), "Trie.Clear");
}

// Span-keyed lookups + StringInternTable. These are the paths where the JIT's devirtualization
// of a struct hasher through a *method*-level generic constraint (ISpanHashProvider on the
// SpanLookupExtensions methods, not on the collection's own type parameter) has to survive AOT
// compilation — every instantiation below is one the ILC has to see and generate.
{
    // The key sits inside a larger buffer, exactly as a parser would hold it: nothing here is
    // ever turned into a string before the probe.
    char[] buffer = "..alpha..beta..".ToCharArray();
    ReadOnlySpan<char> alpha = buffer.AsSpan(2, 5);
    ReadOnlySpan<char> beta = buffer.AsSpan(9, 4);
    ReadOnlySpan<char> missing = "gamma".AsSpan();

    var pairs = new[]
    {
        new KeyValuePair<string, int>("alpha", 1),
        new KeyValuePair<string, int>("beta", 2),
    };

    var frozenDict = new FrozenCelerityDictionary<int, StringXxHash3Hasher>(pairs);
    Check(frozenDict.TryGetValue(alpha, out int fdA) && fdA == 1, "FrozenCelerityDictionary span TryGetValue");
    Check(frozenDict.ContainsKey(beta) && !frozenDict.ContainsKey(missing), "FrozenCelerityDictionary span ContainsKey");

    var frozenSet = new FrozenCeleritySet<StringXxHash3Hasher>(new[] { "alpha", "beta" });
    Check(frozenSet.Contains(alpha) && !frozenSet.Contains(missing), "FrozenCeleritySet span Contains");

    var dict = new CelerityDictionary<string, int, StringFnV1AFullHasher>();
    dict.Add("alpha", 1);
    dict.Add("beta", 2);
    Check(dict.TryGetValue(beta, out int dB) && dB == 2, "CelerityDictionary span TryGetValue");
    Check(dict.ContainsKey(alpha) && !dict.ContainsKey(missing), "CelerityDictionary span ContainsKey");

    var set = new CeleritySet<string, StringFnV1AFullHasher>();
    set.Add("alpha");
    Check(set.Contains(alpha) && !set.Contains(missing), "CeleritySet span Contains");

    var spanTrie = new Trie<int>();
    spanTrie["alpha"] = 1;
    Check(spanTrie.TryGetValue(alpha, out int tA) && tA == 1, "Trie span TryGetValue");
    Check(spanTrie.ContainsKey(alpha) && spanTrie.ContainsPrefix("alp".AsSpan()), "Trie span ContainsKey/ContainsPrefix");

    // Every String*Hasher must answer Hash(s) == Hash(s.AsSpan()) after AOT compilation too —
    // the contract the span probes above are built on.
    var spanHasher = new StringXxHash3Hasher();
    Check(spanHasher.Hash("alpha") == spanHasher.Hash(alpha), "ISpanHashProvider string/span parity");

    // StringInternTable: the miss path allocates, every repeat returns the same reference.
    var interned = new StringInternTable();
    string first = interned.GetOrAdd(alpha);
    string second = interned.GetOrAdd("xxalphaxx".AsSpan(2, 5));
    Check(first == "alpha" && ReferenceEquals(first, second), "StringInternTable canonicalizes by contents");
    Check(interned.Count == 1 && interned.Contains(alpha) && !interned.Contains(missing), "StringInternTable Count/Contains");
    Check(interned.TryGet(alpha, out string? got) && ReferenceEquals(got, first), "StringInternTable.TryGet");
    interned.GetOrAdd(beta);
    int internedSeen = 0;
    foreach (string _ in interned) internedSeen++;
    Check(internedSeen == 2, "StringInternTable struct enumerator");
    interned.Clear();
    Check(interned.Count == 0, "StringInternTable.Clear");

    // A second hasher instantiation, so the ILC generates more than one closed generic.
    var internedStrong = new StringInternTable<StringMurmur3Hasher>();
    Check(ReferenceEquals(internedStrong.GetOrAdd(alpha), internedStrong.GetOrAdd(alpha)),
        "StringInternTable<StringMurmur3Hasher> canonicalizes");
}

// EnumMap — dense array-backed dictionary for enum keys (the .NET EnumMap). Exercise
// the indexer, TryAdd/Add, TryGetValue, Remove, the parallel occupancy vector
// (default value distinct from absent), and the ascending-order struct enumerator.
// DayOfWeek (0..6, contiguous) is a supported small non-negative enum; the switch on
// Unsafe.SizeOf<TEnum>() and the Unsafe.As reinterpret cast must compile to native
// code under AOT.
{
    var m = new EnumMap<DayOfWeek, string>();
    m[DayOfWeek.Monday] = "mon";
    Check(m.TryAdd(DayOfWeek.Tuesday, "tue"), "EnumMap.TryAdd new key");
    Check(!m.TryAdd(DayOfWeek.Tuesday, "x"), "EnumMap.TryAdd duplicate");
    m.Add(DayOfWeek.Sunday, "sun"); // Sunday == 0 is an ordinary key, not a sentinel
    Check(m.TryGetValue(DayOfWeek.Monday, out var v) && v == "mon", "EnumMap indexer round-trip");
    Check(m[DayOfWeek.Sunday] == "sun", "EnumMap zero-valued key round-trip");
    Check(m.Remove(DayOfWeek.Tuesday), "EnumMap.Remove");
    Check(m.Count == 2, "EnumMap count");

    var keys = new List<DayOfWeek>();
    foreach (var kvp in m) keys.Add(kvp.Key);
    Check(keys.Count == 2 && keys[0] == DayOfWeek.Sunday && keys[1] == DayOfWeek.Monday,
        "EnumMap ascending-order enumeration");

    bool enumMapRejectsOutOfRange = false;
    try { _ = new EnumMap<DateTimeKind, int>() { [(DateTimeKind)999] = 1 }; }
    catch (ArgumentOutOfRangeException) { enumMapRejectsOutOfRange = true; }
    Check(enumMapRejectsOutOfRange, "EnumMap rejects out-of-range key");
}

// EnumSet — dense bit-vector set over an enum's underlying values (the .NET EnumSet), the set-shaped
// sibling of the map above. Both are sized by the internal EnumSetInfo<TEnum>, whose type initializer
// reads the enum's declared constants through Enum.GetValuesAsUnderlyingType / Enum.GetUnderlyingType —
// the one place in the library where behaviour depends on enum metadata surviving into the native image,
// and a per-instantiation static constructor ILC has to run at run time. EnumMap above reaches only the
// range half of that (TotalBits / WordCount); All() is the sole reader of DefinedMask, which needs to
// know *which* constants are declared, not just the largest. Exercise the bit ops, All(), the word-wise
// set algebra, the ascending-order enumerator, a second underlying width, and both rejection shapes:
// an unsupported enum at construction and an out-of-range cast at Add.
{
    var s = new EnumSet<DayOfWeek>();
    s.Add(DayOfWeek.Monday);
    Check(s.TryAdd(DayOfWeek.Wednesday), "EnumSet.TryAdd new");
    Check(!s.TryAdd(DayOfWeek.Monday), "EnumSet.TryAdd duplicate");
    s.Add(DayOfWeek.Sunday); // Sunday == 0 is an ordinary element, not a sentinel
    Check(s.Contains(DayOfWeek.Sunday) && s.Contains(DayOfWeek.Monday), "EnumSet.Contains");
    Check(s.Remove(DayOfWeek.Wednesday) && !s.Contains(DayOfWeek.Wednesday), "EnumSet.Remove");
    Check(s.Count == 2, "EnumSet count");

    var order = new List<DayOfWeek>();
    foreach (var day in s) order.Add(day);
    Check(order.Count == 2 && order[0] == DayOfWeek.Sunday && order[1] == DayOfWeek.Monday,
        "EnumSet ascending-order enumeration");

    // All() copies the DefinedMask the type initializer built from the enum's declared constants.
    var all = EnumSet<DayOfWeek>.All();
    Check(all.Count == 7 && all.IsSupersetOf(s), "EnumSet.All from the declared constants");

    // Set algebra between two sets of the same TEnum takes the word-wise path, not the element loop.
    all.ExceptWith(s);
    Check(all.Count == 5 && !all.Contains(DayOfWeek.Monday), "EnumSet.ExceptWith");
    all.UnionWith(s);
    Check(all.Count == 7 && all.SetEquals(EnumSet<DayOfWeek>.All()),
        "EnumSet.UnionWith back to the full universe");
    Check(((IReadOnlySet<DayOfWeek>)s).IsProperSubsetOf(all), "EnumSet IReadOnlySet<T>");

    // A ushort-backed enum: a second instantiation, so the Unsafe.SizeOf<TEnum> switch folds to a
    // different constant and EnumSetInfo runs again over a different underlying type.
    var wide = new EnumSet<AotWideEnum>(new[] { AotWideEnum.Low, AotWideEnum.High });
    Check(wide.Count == 2 && wide.Contains(AotWideEnum.High) && !wide.Contains(AotWideEnum.Mid),
        "EnumSet over a ushort-backed enum");

    bool enumSetRejectsSparse = false;
    try { _ = new EnumSet<AotSparseFlags>(); }
    catch (NotSupportedException) { enumSetRejectsSparse = true; }
    Check(enumSetRejectsSparse, "EnumSet rejects a sparse [Flags] enum");

    bool enumSetRejectsOutOfRange = false;
    try { s.Add((DayOfWeek)999); }
    catch (ArgumentOutOfRangeException) { enumSetRejectsOutOfRange = true; }
    Check(enumSetRejectsOutOfRange, "EnumSet rejects an out-of-range value");
}

// SwissDictionary — SIMD group-probing dictionary (default key out-of-band, like
// the other hash-table dictionaries). Exercise the indexer, TryAdd/Add,
// TryGetValue, Remove (tombstone path), the out-of-band zero / null key, resize
// under collision, and the struct enumerator, across a spread of hashers so the
// Vector128 group-compare path is compiled to native code under AOT.
{
    var d = new SwissDictionary<int, int, Int32WangNaiveHasher>();
    d[42] = 1;
    d[42]++;
    Check(d.TryAdd(7, 100), "SwissDictionary.TryAdd new key");
    Check(!d.TryAdd(7, 999), "SwissDictionary.TryAdd duplicate");
    d.Add(8, 200);
    d[0] = 99; // zero key stored out-of-band, never hashed
    Check(d.TryGetValue(42, out var v) && v == 2, "SwissDictionary indexer round-trip");
    Check(d[0] == 99, "SwissDictionary zero-key round-trip");
    Check(d.Remove(7), "SwissDictionary.Remove (tombstone)");
    var sum = 0;
    foreach (var kvp in d) sum += kvp.Value;
    Check(sum == 2 + 200 + 99, "SwissDictionary enumeration");
    Check(d.Count == 3, "SwissDictionary count");

    // Force several resizes / group overflows to compile the rehash + SIMD probe.
    var grow = new SwissDictionary<int, int, Int32WangNaiveHasher>(capacity: 16);
    for (int i = 1; i <= 500; i++) grow[i] = i * 3;
    bool ok = true;
    for (int i = 1; i <= 500; i++) ok &= grow[i] == i * 3;
    Check(ok && grow.Count == 500, "SwissDictionary resize round-trip");

    var byStr = new SwissDictionary<string, int, StringMurmur3Hasher>(new[]
    {
        new KeyValuePair<string, int>("alice", 1),
        new KeyValuePair<string, int>("bob", 2),
    });
    byStr[null!] = 99; // null key stored out-of-band
    Check(byStr["alice"] == 1 && byStr[null!] == 99 && byStr.Count == 3,
        "SwissDictionary<string, int> IEnumerable ctor + null key");

    var byGuid = new SwissDictionary<Guid, string, GuidHasher>();
    byGuid[Guid.Empty] = "empty"; // out-of-band default-key slot
    var gid = Guid.NewGuid();
    byGuid[gid] = "alice";
    Check(byGuid[gid] == "alice" && byGuid[Guid.Empty] == "empty",
        "SwissDictionary<Guid> round-trip + empty-key slot");
}

// LinkedDictionary — insertion-ordered chained hash dictionary. Exercise the indexer overwrite that
// keeps its position, removal from the middle with the slot reused by the next add, MoveToEnd /
// MoveToFront, first/last peek and pop, the default key stored in the table like any other, growth
// (the rebuild walks the order list), the IEnumerable ctor, and the in-order struct enumerators over a
// reference-typed key and value so a second closed generic is rooted.
{
    var d = new LinkedDictionary<int, string, Int32WangNaiveHasher>();
    d[3] = "three";
    d[1] = "one";
    d[0] = "zero"; // default key: kept in the table and in the order, never hashed
    d.Add(2, "two");
    d[1] = "ONE";  // overwrite keeps 1 in second place
    Check(d.Remove(3, out string? removed) && removed == "three", "LinkedDictionary Remove out value");
    Check(d.TryAdd(5, "five") && !d.TryAdd(5, "dup"), "LinkedDictionary TryAdd");

    var order = new List<int>();
    foreach (var kvp in d) order.Add(kvp.Key);
    Check(order.SequenceEqual(new[] { 1, 0, 2, 5 }) && d[1] == "ONE", "LinkedDictionary insertion order through remove + overwrite");

    Check(d.MoveToEnd(1) && d.MoveToFront(5) && !d.MoveToEnd(42), "LinkedDictionary MoveToEnd / MoveToFront");
    order.Clear();
    foreach (int k in d.Keys) order.Add(k);
    Check(order.SequenceEqual(new[] { 5, 0, 2, 1 }), "LinkedDictionary order after moves");

    Check(d.TryGetFirst(out int firstKey, out _) && firstKey == 5
        && d.TryGetLast(out int lastKey, out string? lastValue) && lastKey == 1 && lastValue == "ONE",
        "LinkedDictionary TryGetFirst / TryGetLast");
    Check(d.TryRemoveFirst(out int poppedFirst, out _) && poppedFirst == 5
        && d.TryRemoveLast(out int poppedLast, out _) && poppedLast == 1 && d.Count == 2,
        "LinkedDictionary TryRemoveFirst / TryRemoveLast");

    // Grow through several rebuilds; the order must come out the same.
    var grow = new LinkedDictionary<int, int, Int32WangNaiveHasher>(capacity: 2);
    for (int i = 500; i >= 1; i--) grow[i] = i * 3;
    for (int i = 2; i <= 500; i += 2) grow.Remove(i);
    int expected = 499;
    bool ok = grow.Count == 250;
    foreach (var kvp in grow) { ok &= kvp.Key == expected && kvp.Value == expected * 3; expected -= 2; }
    Check(ok, "LinkedDictionary resize + remove keeps order");

    var byStr = new LinkedDictionary<string, string, StringMurmur3Hasher>(new[]
    {
        new KeyValuePair<string, string>("bob", "b"),
        new KeyValuePair<string, string>("alice", "a"),
    });
    byStr[null!] = "null"; // null key stored in the table, never handed to the hasher
    var strOrder = new List<string?>();
    foreach (string? value in byStr.Values) strOrder.Add(value);
    Check(strOrder.SequenceEqual(new[] { "b", "a", "null" }) && byStr.ContainsKey(null!),
        "LinkedDictionary<string, string> IEnumerable ctor + null key + Values order");
}

// BiDictionary — one-to-one map threaded through two chain families over one entry array. Exercise
// lookup in both directions, the duplicate-value refusal on Add / TryAdd / the indexer, ForceSet
// evicting the old owner, Remove and RemoveValue (each swaps the last entry into the hole), the default
// key and value stored like any other, growth (the rebuild re-threads both families), the Inverse view,
// and the IEnumerable ctor over reference-typed keys and values so a second closed generic is rooted.
{
    var d = new BiDictionary<int, string, Int32WangNaiveHasher, StringMurmur3Hasher>();
    d.Add(1, "one");
    d[2] = "two";
    d[0] = "zero"; // default key: kept in the table, never hashed
    Check(!d.TryAdd(3, "one") && !d.TryAdd(1, "uno") && d.Count == 3, "BiDictionary TryAdd rejects duplicate key and value");
    bool threw = false;
    try { d[3] = "two"; } catch (ArgumentException) { threw = true; }
    Check(threw && !d.ContainsKey(3), "BiDictionary indexer refuses a value owned by another key");

    Check(d.TryGetKey("two", out int twoKey) && twoKey == 2 && d.GetKey("zero") == 0 && d.ContainsValue("one"),
        "BiDictionary lookup by value");
    Check(d.ForceSet(3, "two") && !d.ContainsKey(2) && d[3] == "two" && d.GetKey("two") == 3,
        "BiDictionary ForceSet moves the value");
    d[1] = "ONE"; // re-point an existing key: the old value is released
    Check(!d.ContainsValue("one") && d.GetKey("ONE") == 1, "BiDictionary indexer re-point");

    Check(d.Remove(0, out string? removed) && removed == "zero", "BiDictionary Remove out value");
    Check(d.RemoveValue("ONE", out int removedKey) && removedKey == 1 && d.Count == 1, "BiDictionary RemoveValue out key");

    // Grow through several rebuilds, then remove half from both ends; both directions must agree.
    var grow = new BiDictionary<int, int, Int32WangNaiveHasher, Int32WangNaiveHasher>(capacity: 2);
    for (int i = 1; i <= 500; i++) grow.Add(i, -i);
    for (int i = 2; i <= 500; i += 4) grow.Remove(i);
    for (int i = -4; i >= -500; i -= 4) grow.RemoveValue(i);
    bool ok = grow.Count == 250;
    for (int i = 1; i <= 500; i++)
    {
        bool live = i % 2 == 1;
        ok &= grow.TryGetValue(i, out int v) == live && (!live || v == -i);
        ok &= grow.TryGetKey(-i, out int k) == live && (!live || k == i);
    }
    long inverseSum = 0;
    foreach (var kvp in grow.Inverse) inverseSum += kvp.Key + kvp.Value;
    Check(ok && inverseSum == 0, "BiDictionary resize + remove keeps both directions");

    var byStr = new BiDictionary<string, string, StringMurmur3Hasher, StringMurmur3Hasher>(new[]
    {
        new KeyValuePair<string, string>("en", "hello"),
        new KeyValuePair<string, string>("fr", "bonjour"),
    });
    byStr[null!] = null!; // null key and null value stored in the table, never handed to the hasher
    var keysOf = new List<string?>();
    foreach (string? value in byStr.Values) keysOf.Add(byStr.GetKey(value!));
    Check(keysOf.Count == 3 && keysOf.Contains("en") && keysOf.Contains(null) && byStr.Inverse["bonjour"] == "fr",
        "BiDictionary<string, string> IEnumerable ctor + null key/value + Inverse");
}

// LinkedSet — the set sibling of LinkedDictionary: the same entry array threading the hash chains and
// the insertion order, without a value. Exercise a duplicate add that keeps its position, removal from
// the middle with the slot reused by the next add, MoveToEnd / MoveToFront, first/last peek and pop, the
// default element stored in the table like any other, growth (the rebuild walks the order list), the
// order-preserving set algebra, the IEnumerable ctor, and the in-order struct enumerator over a
// reference-typed element so a second closed generic is rooted.
{
    var s = new LinkedSet<int, Int32WangNaiveHasher>();
    s.Add(3);
    s.Add(1);
    s.Add(0); // default element: kept in the table and in the order, never hashed
    s.Add(2);
    Check(!s.TryAdd(1) && s.Remove(3) && !s.Remove(3), "LinkedSet TryAdd duplicate / Remove");
    Check(s.TryAdd(5), "LinkedSet TryAdd reuses the freed slot");

    var order = new List<int>();
    foreach (int x in s) order.Add(x);
    Check(order.SequenceEqual(new[] { 1, 0, 2, 5 }) && s.Contains(0), "LinkedSet insertion order through remove + duplicate add");

    Check(s.MoveToEnd(1) && s.MoveToFront(5) && !s.MoveToEnd(42), "LinkedSet MoveToEnd / MoveToFront");
    order.Clear();
    foreach (int x in s) order.Add(x);
    Check(order.SequenceEqual(new[] { 5, 0, 2, 1 }), "LinkedSet order after moves");

    Check(s.TryGetFirst(out int first) && first == 5 && s.TryGetLast(out int last) && last == 1,
        "LinkedSet TryGetFirst / TryGetLast");
    Check(s.TryRemoveFirst(out int poppedFirst) && poppedFirst == 5
        && s.TryRemoveLast(out int poppedLast) && poppedLast == 1 && s.Count == 2,
        "LinkedSet TryRemoveFirst / TryRemoveLast");

    s.UnionWith(new[] { 7, 0, 6 });
    s.ExceptWith(new[] { 2 });
    order.Clear();
    foreach (int x in s) order.Add(x);
    Check(order.SequenceEqual(new[] { 0, 7, 6 }), "LinkedSet UnionWith / ExceptWith keep order");

    // Grow through several rebuilds; the order must come out the same.
    var grow = new LinkedSet<int, Int32WangNaiveHasher>(capacity: 2);
    for (int i = 500; i >= 1; i--) grow.Add(i);
    for (int i = 2; i <= 500; i += 2) grow.Remove(i);
    int expected = 499;
    bool ok = grow.Count == 250;
    foreach (int x in grow) { ok &= x == expected; expected -= 2; }
    Check(ok, "LinkedSet resize + remove keeps order");

    var byStr = new LinkedSet<string, StringMurmur3Hasher>(new[] { "bob", "alice", "bob" });
    byStr.Add(null!); // null element stored in the table, never handed to the hasher
    var strOrder = new List<string?>();
    foreach (string? x in byStr) strOrder.Add(x);
    Check(strOrder.SequenceEqual(new[] { "bob", "alice", null }) && byStr.Contains(null!),
        "LinkedSet<string> IEnumerable ctor dedup + null element order");
}

// SwissSet — the set-shaped sibling of the dictionary above: the same Vector128 group compare over a
// control-byte array and the same tombstone deletion, but a separate closed generic, so the SIMD probe
// has to be emitted again for the set's element layout. Exercise the surface, a fill that forces
// rehashes and group overflow, the tombstone reuse a delete-then-reinsert takes, and the hasher spread.
{
    var s = new SwissSet<int, Int32WangNaiveHasher>();
    s.Add(1);
    Check(s.TryAdd(2), "SwissSet.TryAdd new");
    Check(!s.TryAdd(1), "SwissSet.TryAdd duplicate");
    s.Add(0); // zero element stored out-of-band, never hashed
    Check(s.Contains(0) && s.Contains(1), "SwissSet.Contains");
    Check(s.Remove(2) && !s.Contains(2), "SwissSet.Remove (tombstone)");
    Check(s.TryAdd(2) && s.Contains(2), "SwissSet reuses a tombstoned slot");
    var count = 0;
    foreach (var _ in s) count++;
    Check(count == s.Count && s.Count == 3, "SwissSet enumeration/count");

    // Force several resizes / group overflows to compile the rehash + SIMD probe.
    var grow = new SwissSet<int, Int32WangNaiveHasher>(capacity: 16);
    for (int i = 1; i <= 500; i++) grow.Add(i);
    bool ok = true;
    for (int i = 1; i <= 500; i++) ok &= grow.Contains(i);
    Check(ok && grow.Count == 500, "SwissSet resize round-trip");
    grow.TrimExcess();
    Check(grow.Count == 500 && grow.Contains(500), "SwissSet.TrimExcess");

    var byStr = new SwissSet<string, StringMurmur3Hasher>(new[] { "alice", "bob", "alice" });
    byStr.Add(null!); // null element stored out-of-band
    Check(byStr.Count == 3 && byStr.Contains(null!) && byStr.Contains("alice"),
        "SwissSet<string> IEnumerable ctor + null element");

    var byGuid = new SwissSet<Guid, GuidHasher>();
    var gid = Guid.NewGuid();
    byGuid.Add(gid);
    byGuid.Add(Guid.Empty); // out-of-band default-element slot
    Check(((IReadOnlySet<Guid>)byGuid).SetEquals(new[] { gid, Guid.Empty }),
        "SwissSet<Guid> round-trip + empty-guid slot");
}

// HashCachingDictionary — struct-of-arrays dictionary with a cached-fingerprint
// side array (default key out-of-band, like the other hash-table dictionaries).
// Exercise the indexer, TryAdd/Add, TryGetValue, Remove (backward-shift path),
// the out-of-band zero / null key, resize under collision, and the struct
// enumerator, across a spread of hashers so the fingerprint probe path is
// compiled to native code under AOT.
{
    var d = new HashCachingDictionary<int, int, Int32WangNaiveHasher>();
    d[42] = 1;
    d[42]++;
    Check(d.TryAdd(7, 100), "HashCachingDictionary.TryAdd new key");
    Check(!d.TryAdd(7, 999), "HashCachingDictionary.TryAdd duplicate");
    d.Add(8, 200);
    d[0] = 99; // zero key stored out-of-band, never hashed
    Check(d.TryGetValue(42, out var v) && v == 2, "HashCachingDictionary indexer round-trip");
    Check(d[0] == 99, "HashCachingDictionary zero-key round-trip");
    Check(d.Remove(7), "HashCachingDictionary.Remove (backward-shift)");
    var sum = 0;
    foreach (var kvp in d) sum += kvp.Value;
    Check(sum == 2 + 200 + 99, "HashCachingDictionary enumeration");
    Check(d.Count == 3, "HashCachingDictionary count");

    // Force several resizes / collision clusters to compile the rehash + probe.
    var grow = new HashCachingDictionary<int, int, Int32WangNaiveHasher>(capacity: 16);
    for (int i = 1; i <= 500; i++) grow[i] = i * 3;
    bool ok = true;
    for (int i = 1; i <= 500; i++) ok &= grow[i] == i * 3;
    Check(ok && grow.Count == 500, "HashCachingDictionary resize round-trip");

    var byStr = new HashCachingDictionary<string, int, StringMurmur3Hasher>(new[]
    {
        new KeyValuePair<string, int>("alice", 1),
        new KeyValuePair<string, int>("bob", 2),
    });
    byStr[null!] = 99; // null key stored out-of-band
    Check(byStr["alice"] == 1 && byStr[null!] == 99 && byStr.Count == 3,
        "HashCachingDictionary<string, int> IEnumerable ctor + null key");

    var byGuid = new HashCachingDictionary<Guid, string, GuidHasher>();
    byGuid[Guid.Empty] = "empty"; // out-of-band default-key slot
    var gid = Guid.NewGuid();
    byGuid[gid] = "alice";
    Check(byGuid[gid] == "alice" && byGuid[Guid.Empty] == "empty",
        "HashCachingDictionary<Guid> round-trip + empty-key slot");
}

// HashCachingSet — the set-shaped sibling of the dictionary above: the same cached-fingerprint side
// array and backward-shift deletion over a separate closed generic. The fingerprint probe short-circuits
// before it touches an element, so the arm that never calls EqualityComparer<T>.Default is only compiled
// for this instantiation if the set itself is constructed. Exercise the surface, a fill that makes the
// rehash recompute every fingerprint, and the hasher spread.
{
    var s = new HashCachingSet<int, Int32WangNaiveHasher>();
    s.Add(1);
    Check(s.TryAdd(2), "HashCachingSet.TryAdd new");
    Check(!s.TryAdd(1), "HashCachingSet.TryAdd duplicate");
    s.Add(0); // zero element stored out-of-band, never hashed
    Check(s.Contains(0) && s.Contains(1), "HashCachingSet.Contains");
    Check(s.Remove(2) && !s.Contains(2), "HashCachingSet.Remove (backward-shift)");
    var count = 0;
    foreach (var _ in s) count++;
    Check(count == s.Count && s.Count == 2, "HashCachingSet enumeration/count");

    // Force several resizes / collision clusters to compile the rehash + fingerprint probe.
    var grow = new HashCachingSet<int, Int32WangNaiveHasher>(capacity: 16);
    for (int i = 1; i <= 500; i++) grow.Add(i);
    bool ok = true;
    for (int i = 1; i <= 500; i++) ok &= grow.Contains(i);
    Check(ok && grow.Count == 500 && grow.EnsureCapacity(1_024) >= 1_024,
        "HashCachingSet resize round-trip + EnsureCapacity");

    var byStr = new HashCachingSet<string, StringMurmur3Hasher>(new[] { "alice", "bob", "alice" });
    byStr.Add(null!); // null element stored out-of-band
    Check(byStr.Count == 3 && byStr.Contains(null!) && byStr.Contains("alice"),
        "HashCachingSet<string> IEnumerable ctor + null element");

    var byGuid = new HashCachingSet<Guid, GuidHasher>();
    var gid = Guid.NewGuid();
    byGuid.Add(gid);
    byGuid.Add(Guid.Empty); // out-of-band default-element slot
    Check(((IReadOnlySet<Guid>)byGuid).SetEquals(new[] { gid, Guid.Empty }),
        "HashCachingSet<Guid> round-trip + empty-guid slot");
}

// BloomFilter — probabilistic membership filter (no out-of-band slot; default(T) is
// an ordinary element, a null reference is mapped to a fixed base hash so the hasher
// is never called with null). Exercise Add / Contains / Clear / Count / UnionWith and
// the IEnumerable ctor across int / Guid / string instantiations so the AOT publish
// compiles the double-hashing probe path and the popcount-based fill estimate.
{
    var filter = new BloomFilter<int, Int32WangNaiveHasher>(1000);
    filter.Add(42);
    filter.Add(0); // zero is an ordinary element, not a sentinel
    Check(filter.Contains(42) && filter.Contains(0), "BloomFilter add/contains");
    Check(!filter.Contains(7), "BloomFilter negative lookup");
    Check(filter.Count == 2, "BloomFilter count");
    Check(filter.BitCount >= 64 && (filter.BitCount & (filter.BitCount - 1)) == 0,
        "BloomFilter power-of-two bit count");
    Check(filter.HashCount >= 1, "BloomFilter hash count");

    // No false negatives across a larger fill.
    var big = new BloomFilter<int, Int32WangNaiveHasher>(1000);
    for (int i = 1; i <= 500; i++) big.Add(i * 3);
    bool noFalseNegatives = true;
    for (int i = 1; i <= 500; i++) noFalseNegatives &= big.Contains(i * 3);
    Check(noFalseNegatives, "BloomFilter no false negatives");
    Check(big.CurrentFalsePositiveProbability > 0d, "BloomFilter current FP probability");

    // UnionWith merges two equally-sized filters.
    var other = new BloomFilter<int, Int32WangNaiveHasher>(1000);
    other.Add(99999);
    filter.UnionWith(other);
    Check(filter.Contains(99999), "BloomFilter UnionWith");

    filter.Clear();
    Check(filter.Count == 0 && !filter.Contains(42), "BloomFilter clear");

    // String elements via the IEnumerable ctor, plus the out-of-band null reference
    // (StringFnV1AHasher throws on null; BloomFilter must not call it with null).
    var strFilter = new BloomFilter<string, StringFnV1AHasher>(new[] { "alice", "bob" });
    strFilter.Add(null!);
    Check(strFilter.Contains("alice") && strFilter.Contains("bob") && strFilter.Contains(null!),
        "BloomFilter<string> ctor + null element");

    var guidFilter = new BloomFilter<Guid, GuidHasher>(100);
    guidFilter.Add(Guid.Empty); // ordinary element, no out-of-band slot
    Check(guidFilter.Contains(Guid.Empty), "BloomFilter<Guid> empty-guid element");
}

// CuckooFilter — probabilistic membership filter that, unlike BloomFilter, supports
// deletion. Exercise Add / TryAdd / Contains / Remove / Clear / Count / UnionWith and
// the IEnumerable ctor across int / Guid / string instantiations so the AOT publish
// compiles the partial-key cuckoo probe + eviction path and the fingerprint masking.
{
    var filter = new CuckooFilter<int, Int32Murmur3Hasher>(1000);
    filter.Add(42);
    filter.Add(0); // zero is an ordinary element, not a sentinel
    Check(filter.Contains(42) && filter.Contains(0), "CuckooFilter add/contains");
    Check(!filter.Contains(7), "CuckooFilter negative lookup");
    Check(filter.Count == 2, "CuckooFilter count");
    Check(filter.BucketCount >= 1 && (filter.BucketCount & (filter.BucketCount - 1)) == 0,
        "CuckooFilter power-of-two bucket count");
    Check(filter.FingerprintBits is >= 1 and <= 16, "CuckooFilter fingerprint width");

    // Remove — the differentiator from BloomFilter — deletes without false negatives.
    Check(filter.Remove(42) && !filter.Contains(42), "CuckooFilter remove");
    Check(filter.Count == 1, "CuckooFilter count after remove");

    // No false negatives across a larger fill.
    var big = new CuckooFilter<int, Int32Murmur3Hasher>(2000);
    for (int i = 1; i <= 500; i++) big.Add(i * 3);
    bool noFalseNegatives = true;
    for (int i = 1; i <= 500; i++) noFalseNegatives &= big.Contains(i * 3);
    Check(noFalseNegatives, "CuckooFilter no false negatives");
    Check(big.LoadFactor > 0d, "CuckooFilter load factor");

    // UnionWith merges two equally-sized filters.
    var other = new CuckooFilter<int, Int32Murmur3Hasher>(1000);
    other.Add(99999);
    filter.UnionWith(other);
    Check(filter.Contains(99999), "CuckooFilter UnionWith");

    filter.Clear();
    Check(filter.Count == 0 && !filter.Contains(0), "CuckooFilter clear");

    // String elements via the IEnumerable ctor, plus the out-of-band null reference
    // (StringFnV1AHasher throws on null; CuckooFilter must not call it with null).
    var strFilter = new CuckooFilter<string, StringFnV1AHasher>(new[] { "alice", "bob" });
    strFilter.Add(null!);
    Check(strFilter.Contains("alice") && strFilter.Contains("bob") && strFilter.Contains(null!),
        "CuckooFilter<string> ctor + null element");
    Check(strFilter.Remove(null!) && !strFilter.Contains(null!),
        "CuckooFilter<string> remove null element");

    var guidFilter = new CuckooFilter<Guid, GuidHasher>(100);
    guidFilter.Add(Guid.Empty); // ordinary element, no out-of-band slot
    Check(guidFilter.Contains(Guid.Empty), "CuckooFilter<Guid> empty-guid element");
}

// XorFilter — build-once, immutable probabilistic membership filter (no out-of-band
// slot; default(T) is an ordinary element, a null reference is mapped to a fixed base
// hash so the hasher is never called with null). Exercise the IEnumerable ctor across
// int / Guid / string instantiations so the AOT publish compiles the peeling
// construction and the three-probe query path, plus the empty-filter short-circuit.
{
    var filter = new XorFilter<int, Int32WangNaiveHasher>(new[] { 42, 0, 7, 100, -3 });
    Check(filter.Contains(42) && filter.Contains(0) && filter.Contains(-3), "XorFilter build/contains");
    Check(filter.Count == 5, "XorFilter count");
    Check(filter.SlotCount % 3 == 0 && filter.SlotCount >= filter.Count, "XorFilter slot count");
    Check(XorFilter<int, Int32WangNaiveHasher>.FingerprintBits == 8, "XorFilter fingerprint width");

    // No false negatives across a larger fill (exercises the peel + reseed path).
    var big = new XorFilter<int, Int32WangNaiveHasher>(Enumerable.Range(1, 2000).Select(i => i * 3).ToArray());
    bool noFalseNegatives = true;
    for (int i = 1; i <= 2000; i++) noFalseNegatives &= big.Contains(i * 3);
    Check(noFalseNegatives, "XorFilter no false negatives");
    Check(big.BitsPerElement > 8d && big.BitsPerElement < 12d, "XorFilter bits/element");

    // Empty filter reports everything absent via the _count == 0 short-circuit.
    var empty = new XorFilter<int, Int32WangNaiveHasher>(Array.Empty<int>());
    Check(empty.Count == 0 && !empty.Contains(1), "XorFilter empty reports absent");

    // String elements via the IEnumerable ctor, plus the out-of-band null reference
    // (StringFnV1AHasher throws on null; XorFilter must not call it with null).
    var strFilter = new XorFilter<string, StringFnV1AHasher>(new[] { "alice", "bob", null! });
    Check(strFilter.Contains("alice") && strFilter.Contains("bob") && strFilter.Contains(null!),
        "XorFilter<string> ctor + null element");

    var guidXor = new XorFilter<Guid, GuidHasher>(new[] { Guid.Empty, Guid.NewGuid() });
    Check(guidXor.Contains(Guid.Empty), "XorFilter<Guid> empty-guid element");
}

// BinaryFuseFilter — XorFilter's build-once successor: the same 8-bit fingerprint and three-read query,
// over consecutive power-of-two segments. Exercise the segment-sorted peel across int / Guid / string
// instantiations, the null element that must never reach the string hasher, and the empty short-circuit.
{
    var filter = new BinaryFuseFilter<int, Int32WangNaiveHasher>(new[] { 42, 0, 7, 100, -3 });
    Check(filter.Contains(42) && filter.Contains(0) && filter.Contains(-3), "BinaryFuseFilter build/contains");
    Check(filter.Count == 5 && filter.SlotCount >= filter.Count, "BinaryFuseFilter count and slot count");
    Check(BinaryFuseFilter<int, Int32WangNaiveHasher>.FingerprintBits == 8, "BinaryFuseFilter fingerprint width");

    var big = new BinaryFuseFilter<int, Int32WangNaiveHasher>(Enumerable.Range(1, 50_000).Select(i => i * 3).ToArray());
    bool noFalseNegatives = true;
    for (int i = 1; i <= 50_000; i++) noFalseNegatives &= big.Contains(i * 3);
    Check(noFalseNegatives, "BinaryFuseFilter no false negatives");
    Check(big.BitsPerElement > 9d && big.BitsPerElement < 10d, "BinaryFuseFilter bits/element");

    var empty = new BinaryFuseFilter<int, Int32WangNaiveHasher>(Array.Empty<int>());
    Check(empty.Count == 0 && !empty.Contains(1), "BinaryFuseFilter empty reports absent");

    var strFuse = new BinaryFuseFilter<string, StringFnV1AHasher>(new[] { "alice", "bob", null! });
    Check(strFuse.Contains("alice") && strFuse.Contains("bob") && strFuse.Contains(null!),
        "BinaryFuseFilter<string> ctor + null element");

    var guidFuse = new BinaryFuseFilter<Guid, GuidHasher>(new[] { Guid.Empty, Guid.NewGuid() });
    Check(guidFuse.Contains(Guid.Empty), "BinaryFuseFilter<Guid> empty-guid element");

    var fuse64 = new BinaryFuseFilter<long, Int64WangHasher>(new long[] { 1, 2, 3 });
    Check(fuse64.Contains(1) && fuse64.Contains(2) && fuse64.Contains(3), "BinaryFuseFilter with a 64-bit hasher");
}

// RangeFilter — build-once range filter over ulong keys, stored in an EliasFanoSequence. Exercise both modes
// (hashed keys and exact distances), a range straddling a block boundary, the conservative answer for a range
// longer than the tuned length, and the empty filter, so the AOT publish compiles the pooled build buffer and
// every query path.
{
    ulong[] sparse = [3, 1UL << 40, 1UL << 50, ulong.MaxValue - 5];
    var filter = new RangeFilter(sparse, 64, 0.01);
    Check(!filter.IsExact && filter.Count == 4, "RangeFilter hashed mode");
    bool noFalseNegatives = true;
    foreach (ulong key in sparse)
        noFalseNegatives &= filter.MayContain(key) && filter.MayContainRange(key - Math.Min(key, 40), key + Math.Min(ulong.MaxValue - key, 40));
    Check(noFalseNegatives, "RangeFilter no false negatives");
    Check(!filter.MayContainRange(0, 2), "RangeFilter below the smallest key");
    Check(filter.MayContainRange(4, 1000), "RangeFilter long range is conservative");
    Check(filter.BitsPerKey > 0 && filter.FalsePositiveRate == 0.01, "RangeFilter properties");

    var exact = new RangeFilter(Enumerable.Range(0, 1000).Select(i => (ulong)i * 100).ToArray(), 64, 0.01);
    Check(exact.IsExact && exact.MayContainRange(150, 250) && !exact.MayContainRange(101, 199), "RangeFilter exact mode");

    var empty = new RangeFilter([], 64, 0.01);
    Check(empty.Count == 0 && !empty.MayContainRange(0, ulong.MaxValue), "RangeFilter empty reports absent");
}

// IpPrefixTable — build-once longest-prefix match over IPv4 and IPv6 prefixes in a 64-way compressed trie.
// Exercise both families, a nested chain with a hole that the shorter prefix must resume after, the host
// routes in each family's padded last level, every lookup overload (IPAddress, bytes, numeric V4 and V6), the
// IPNetwork keys rebuilt on each read, and an exact lookup, so the AOT publish compiles each path.
{
    var prefixTable = new IpPrefixTable<string>(new Dictionary<System.Net.IPNetwork, string>
    {
        [System.Net.IPNetwork.Parse("0.0.0.0/0")] = "default",
        [System.Net.IPNetwork.Parse("10.0.0.0/8")] = "ten",
        [System.Net.IPNetwork.Parse("10.1.2.0/24")] = "lan",
        [System.Net.IPNetwork.Parse("10.1.2.3/32")] = "host",
        [System.Net.IPNetwork.Parse("2001:db8::/32")] = "doc",
        [System.Net.IPNetwork.Parse("2001:db8::1/128")] = "doc-host",
    });

    Check(prefixTable.Count == 6 && prefixTable.IPv4Count == 4 && prefixTable.IPv6Count == 2, "IpPrefixTable counts");
    Check(prefixTable.TryGetLongestPrefix(System.Net.IPAddress.Parse("10.1.2.3"), out string? ipHost) && ipHost == "host"
        && prefixTable.TryGetLongestPrefix(System.Net.IPAddress.Parse("10.1.2.4"), out string? ipLan) && ipLan == "lan"
        && prefixTable.TryGetLongestPrefix(System.Net.IPAddress.Parse("10.1.3.0"), out string? ipTen) && ipTen == "ten"
        && prefixTable.TryGetLongestPrefixV4(0x0B00_0000, out string? ipDefault) && ipDefault == "default", "IpPrefixTable IPv4 longest match");
    Check(prefixTable.TryGetLongestPrefix(System.Net.IPAddress.Parse("2001:db8::1"), out System.Net.IPNetwork ipMatch, out string? ipDoc)
        && ipDoc == "doc-host" && ipMatch.PrefixLength == 128
        && prefixTable.TryGetLongestPrefix(System.Net.IPAddress.Parse("2001:db8::2").GetAddressBytes(), out string? ipDocNet) && ipDocNet == "doc"
        && prefixTable.TryGetLongestPrefixV6(new UInt128(0x2001_0DB8_0000_0000, 1), out string? ipDocHostNumeric) && ipDocHostNumeric == "doc-host"
        && prefixTable.TryGetLongestPrefixV6(new UInt128(0x2001_0DB8_0000_0000, 3), out string? ipDocNumeric) && ipDocNumeric == "doc"
        && !prefixTable.TryGetLongestPrefix(System.Net.IPAddress.Parse("2001:db9::1"), out _), "IpPrefixTable IPv6 longest match");
    Check(prefixTable[System.Net.IPNetwork.Parse("10.0.0.0/8")] == "ten" && !prefixTable.ContainsKey(System.Net.IPNetwork.Parse("10.1.0.0/16"))
        && prefixTable.Keys.First().ToString() == "0.0.0.0/0" && prefixTable.Keys.Last().ToString() == "2001:db8::1/128", "IpPrefixTable exact lookup and order");
}

// MinimalPerfectHash — build-once key -> [0, n) bijection that stores no keys. Exercise the 32-bit and
// 64-bit hasher paths, the sort-based duplicate fold, the exact table for keys sharing a full hash, the
// null key that must never reach the string hasher, and the rank lookup across several levels.
{
    int[] ids = Enumerable.Range(0, 5000).Select(i => i * 31 + 7).ToArray();
    var mph = new MinimalPerfectHash<int, Int32Murmur3Hasher>(ids.Concat(ids.Take(100)));
    var seen = new bool[mph.Count];
    bool bijection = mph.Count == ids.Length;
    foreach (int id in ids)
    {
        int index = mph.GetIndex(id);
        bijection &= index >= 0 && index < mph.Count && !seen[index];
        if (bijection) seen[index] = true;
    }
    Check(bijection, "MinimalPerfectHash bijection with duplicates folded");
    Check(mph.LevelCount > 1 && mph.BitsPerKey > 3d && mph.BitsPerKey < 5d, "MinimalPerfectHash levels and bits/key");

    var words = new MinimalPerfectHash<string, StringFnV1AHasher>(new[] { "alpha", "beta", null!, "" });
    Check(words.Count == 4 && new[] { words.GetIndex("alpha"), words.GetIndex("beta"), words.GetIndex(null!), words.GetIndex("") }
        .Distinct().Count() == 4, "MinimalPerfectHash<string> with a null key");

    var wide = new MinimalPerfectHash<string, StringXxHash3Hasher>(new[] { "x", "y", "z" }, 3.0);
    Check(wide.Count == 3 && wide.FallbackCount == 0 && wide.Gamma == 3.0, "MinimalPerfectHash 64-bit hasher path");

    var colliding = new MinimalPerfectHash<int, AotConstantHasher>(new[] { 1, 2, 3, 3 });
    Check(colliding.Count == 3 && colliding.FallbackCount == 3 && colliding.GetIndex(9) == -1,
        "MinimalPerfectHash exact table for shared hashes");
}

// BitSet — dense exact bit vector. Exercise Set / Get / Flip / SetAll / Count
// (popcount), the SIMD-accelerated bulk And / Or / Xor / Not, the tail-bit masking
// past Length, and both enumerators so the AOT publish compiles the Vector<ulong>
// bulk paths and the TrailingZeroCount set-bit walk.
{
    var bits = new BitSet(130); // 3 words, 62 tail bits past Length
    bits.Set(0, true);
    bits[64] = true;
    bits[129] = true;
    Check(bits.Length == 130 && bits.Count == 3, "BitSet set + popcount");
    Check(bits[0] && bits[64] && bits[129] && !bits[1], "BitSet get");
    Check(bits.Flip(1) && bits[1], "BitSet flip");
    bits.Set(1, false);

    bits.SetAll(true);
    Check(bits.Count == 130 && bits.All(), "BitSet SetAll + tail masking");
    bits.Not();
    Check(bits.Count == 0 && bits.None(), "BitSet Not");

    var a = new BitSet(1000);
    var b = new BitSet(1000);
    for (int i = 0; i < 1000; i += 2) a[i] = true;     // evens
    for (int i = 0; i < 1000; i += 3) b[i] = true;     // multiples of 3
    var union = new BitSet(1000);
    union.Or(a).Or(b);
    bool orOk = true;
    for (int i = 0; i < 1000; i++) orOk &= union[i] == (i % 2 == 0 || i % 3 == 0);
    Check(orOk, "BitSet SIMD Or");

    var inter = new BitSet((bool[])ToBoolArray(a));
    inter.And(b);
    bool andOk = true;
    for (int i = 0; i < 1000; i++) andOk &= inter[i] == (i % 2 == 0 && i % 3 == 0);
    Check(andOk, "BitSet SIMD And");

    var sparse = new BitSet(300);
    sparse[7] = true;
    sparse[256] = true;
    var setBits = new List<int>();
    foreach (int idx in sparse.EnumerateSetBits()) setBits.Add(idx);
    Check(setBits.Count == 2 && setBits[0] == 7 && setBits[1] == 256, "BitSet EnumerateSetBits");

    int trueCount = 0;
    foreach (bool bit in sparse) if (bit) trueCount++;
    Check(trueCount == 2, "BitSet value enumerator");

    static bool[] ToBoolArray(BitSet src)
    {
        var arr = new bool[src.Length];
        for (int i = 0; i < src.Length; i++) arr[i] = src[i];
        return arr;
    }
}

// SuccinctTrie — the immutable LOUDS-encoded counterpart to Trie, and the composition
// RankSelectBitVector's documentation names. Its whole navigation runs through that type's rank and select
// — as WaveletTree's does, one vector per level — so the AOT publish has to keep both collections' generic
// instantiations alive together, plus both of this one's traversal shapes (the struct enumerator and the
// compiler-generated prefix iterators). Exercise
// both constructors, exact and span-keyed lookup, the prefix surface, longest-prefix match, ordered
// enumeration, and the two properties that report what the encoding costs.
{
    var succinct = new SuccinctTrie<int>(new[]
    {
        new KeyValuePair<string, int>("car", 3),
        new KeyValuePair<string, int>("cart", 4),
        new KeyValuePair<string, int>("cat", 5),
        new KeyValuePair<string, int>("dog", 6),
        new KeyValuePair<string, int>("", 0),   // the empty string terminates at the root
    });

    Check(succinct.Count == 5 && succinct["cart"] == 4 && succinct[""] == 0,
        "SuccinctTrie entries ctor + empty-string key");
    Check(succinct.NodeCount == 9 && succinct.IndexSizeInBytes > 0, "SuccinctTrie encoding size");
    Check(succinct.TryGetValue("cat", out int succinctCat) && succinctCat == 5, "SuccinctTrie.TryGetValue");
    Check(!succinct.TryGetValue("ca", out _), "SuccinctTrie interior node is not a key");
    Check(succinct.ContainsKey("dog") && !succinct.ContainsKey("do"), "SuccinctTrie.ContainsKey");
    Check(succinct.ContainsPrefix("ca") && !succinct.ContainsPrefix("z"), "SuccinctTrie.ContainsPrefix");

    // The span overloads descend the same path without materializing a string.
    ReadOnlySpan<char> carSlice = ">>cart<<".AsSpan(2, 4);
    Check(succinct.ContainsKey(carSlice) && succinct.TryGetValue(carSlice, out int spanValue) && spanValue == 4,
        "SuccinctTrie span-keyed lookup");

    var succinctPrefixed = new List<string>();
    foreach (var kvp in succinct.GetByPrefix("car")) succinctPrefixed.Add(kvp.Key);
    Check(succinctPrefixed.Count == 2 && succinctPrefixed[0] == "car" && succinctPrefixed[1] == "cart",
        "SuccinctTrie.GetByPrefix ordered subtree walk");
    Check(!succinct.GetByPrefix("zz").Any(), "SuccinctTrie.GetByPrefix on a missing prefix yields nothing");
    Check(new List<string>(succinct.GetKeysWithPrefix("do")) is [ "dog" ], "SuccinctTrie.GetKeysWithPrefix");

    Check(succinct.TryGetLongestPrefix("cartoon", out string? succinctLongest, out int succinctLongestValue)
        && succinctLongest == "cart" && succinctLongestValue == 4, "SuccinctTrie.TryGetLongestPrefix");
    Check(succinct.TryGetLongestPrefix("zzz", out string? succinctRoot, out _) && succinctRoot!.Length == 0,
        "SuccinctTrie.TryGetLongestPrefix falls back to the empty key");

    var succinctKeys = new List<string>();
    foreach (var kvp in succinct) succinctKeys.Add(kvp.Key);
    Check(succinctKeys is ["", "car", "cart", "cat", "dog"], "SuccinctTrie ordered enumeration");
    Check(new List<int>(succinct.Values) is [0, 3, 4, 5, 6], "SuccinctTrie.Values aligned with Keys");

    // The snapshot constructor: fill a mutable trie, then freeze it.
    var toFreeze = new Trie<string>();
    toFreeze["alpha"] = "a";
    toFreeze["alpine"] = "b";
    var frozenTrie = new SuccinctTrie<string>(toFreeze);
    Check(frozenTrie.Count == 2 && frozenTrie["alpine"] == "b", "SuccinctTrie Trie-snapshot ctor");

    IReadOnlyDictionary<string, int> succinctView = succinct;
    Check(succinctView.Count == 5 && succinctView.ContainsKey("cat") && succinctView["dog"] == 6,
        "SuccinctTrie IReadOnlyDictionary surface");
}

// RankSelectBitVector — immutable succinct rank/select index over a dense bit vector.
// Exercise all three constructors, the O(1) Rank / Rank0, the O(log n) Select and its
// Try counterpart, and ToBitSet, over a vector long enough to span several 256-bit
// superblocks so the AOT publish compiles the two-level index build, the superblock
// binary search, and the within-word popcount narrowing.
{
    var sparse = new RankSelectBitVector(1000, new[] { 0, 63, 64, 255, 256, 700, 999 });
    Check(sparse.Length == 1000 && sparse.Count == 7, "RankSelectBitVector positions ctor");
    Check(sparse.Rank(0) == 0 && sparse.Rank(64) == 2 && sparse.Rank(1000) == 7, "RankSelectBitVector rank");
    Check(sparse.Rank0(64) == 62 && sparse.Rank0(1000) == 993, "RankSelectBitVector rank0");
    Check(sparse.Select(0) == 0 && sparse.Select(3) == 255 && sparse.Select(6) == 999, "RankSelectBitVector select");
    Check(sparse.TrySelect(1, out int secondSetBit) && secondSetBit == 63, "RankSelectBitVector try-select");
    Check(!sparse.TrySelect(7, out int noSuchBit) && noSuchBit == -1, "RankSelectBitVector try-select past the end");
    Check(sparse.Count0 == 993 && sparse.Select0(0) == 1 && sparse.Select0(61) == 62, "RankSelectBitVector select0");
    Check(sparse.TrySelect0(62, out int clearAfter64) && clearAfter64 == 65, "RankSelectBitVector try-select0");
    Check(!sparse.TrySelect0(993, out int noSuchClear) && noSuchClear == -1, "RankSelectBitVector try-select0 past the end");
    Check(sparse[256] && !sparse[257], "RankSelectBitVector get");
    Check(sparse.IndexSizeInBytes > 0, "RankSelectBitVector index size");

    var dense = new BitSet(600);
    for (int i = 0; i < 600; i += 3) dense[i] = true;
    var indexed = new RankSelectBitVector(dense);
    bool rankOk = true;
    for (int i = 0; i <= 600; i++) rankOk &= indexed.Rank(i) == ((i + 2) / 3);
    Check(rankOk, "RankSelectBitVector BitSet snapshot rank");
    bool selectOk = true;
    for (int k = 0; k < indexed.Count; k++) selectOk &= indexed.Select(k) == k * 3;
    Check(selectOk, "RankSelectBitVector BitSet snapshot select");

    var packed = new RankSelectBitVector(128, new ulong[] { ulong.MaxValue, 0b101UL });
    Check(packed.Count == 66 && packed.Select(65) == 66, "RankSelectBitVector packed-words ctor");

    BitSet roundTrip = indexed.ToBitSet();
    Check(roundTrip.Length == 600 && roundTrip.Count == indexed.Count, "RankSelectBitVector ToBitSet");
}

// WaveletTree — immutable succinct index over a fixed sequence of ints, built on one
// RankSelectBitVector per level. Exercise the coordinate compression, the indexer's
// level walk, Rank / RangeRank / Select / TrySelect, Quantile and RangeCount, plus the
// two level-free degenerate shapes, over a sequence long enough to span several 256-bit
// superblocks so the AOT publish compiles the stable partition, the interval descent and
// the ArrayPool scratch path.
{
    int[] values = new int[600];
    for (int i = 0; i < values.Length; i++) values[i] = (i * 7) % 11;
    var wavelet = new WaveletTree(values);

    Check(wavelet.Length == 600 && wavelet.AlphabetSize == 11, "WaveletTree compression");
    Check(wavelet.LevelCount == 4, "WaveletTree level count");
    Check(wavelet.IndexSizeInBytes > 0, "WaveletTree index size");

    bool valuesOk = true;
    for (int i = 0; i < values.Length; i++) valuesOk &= wavelet[i] == values[i];
    Check(valuesOk, "WaveletTree indexer");

    int[] sorted = (int[])values.Clone();
    Array.Sort(sorted);
    Check(wavelet.Quantile(0, 600, 0) == sorted[0], "WaveletTree quantile minimum");
    Check(wavelet.Quantile(0, 600, 299) == sorted[299], "WaveletTree quantile median");
    Check(wavelet.Quantile(0, 600, 599) == sorted[599], "WaveletTree quantile maximum");

    int inBand = 0;
    for (int i = 100; i < 400; i++) if (values[i] >= 3 && values[i] <= 7) inBand++;
    Check(wavelet.RangeCount(100, 300, 3, 7) == inBand, "WaveletTree range count");
    Check(wavelet.RangeCount(100, 300, 20, 30) == 0, "WaveletTree range count outside the alphabet");

    int occurrences = 0;
    for (int i = 0; i < values.Length; i++) if (values[i] == 5) occurrences++;
    Check(wavelet.Rank(600, 5) == occurrences, "WaveletTree rank");
    Check(wavelet.RangeRank(0, 600, 5) == occurrences, "WaveletTree range rank");
    Check(wavelet[wavelet.Select(0, 5)] == 5, "WaveletTree select");
    Check(!wavelet.TrySelect(occurrences, 5, out int noSuchOccurrence) && noSuchOccurrence == -1,
        "WaveletTree try-select past the last occurrence");

    int replayed = 0;
    foreach (int value in wavelet) replayed += value;
    Check(replayed == values.Sum(), "WaveletTree enumeration");

    var single = new WaveletTree(new[] { 9, 9, 9 });
    Check(single.LevelCount == 0 && single.Quantile(0, 3, 2) == 9, "WaveletTree single-symbol alphabet");
    var empty = new WaveletTree(Array.Empty<int>());
    Check(empty.Length == 0 && empty.AlphabetSize == 0, "WaveletTree empty sequence");
}

// EliasFanoSequence — immutable compressed sequence of non-decreasing longs. Exercise the
// split-point choice, the sampled select behind the indexer, the zero-select and low-bit
// binary search behind every lower-bound query, and the set-bit walk of the enumerator,
// over a sequence long enough to span several select samples and low parts that straddle
// word boundaries.
{
    long[] offsets = new long[1000];
    for (int i = 0; i < offsets.Length; i++) offsets[i] = i * 97L + (i % 3 == 0 ? 0 : 5);
    var elias = new EliasFanoSequence(offsets);

    Check(elias.Count == 1000 && elias.LowBitCount == 6, "EliasFanoSequence split point");
    Check(elias.MemoryUsageInBytes > 0 && elias.MemoryUsageInBytes < offsets.Length * sizeof(long),
        "EliasFanoSequence memory usage");

    bool offsetsOk = true;
    for (int i = 0; i < offsets.Length; i++) offsetsOk &= elias[i] == offsets[i];
    Check(offsetsOk, "EliasFanoSequence indexer");

    Check(elias.CountLessThan(0) == 0 && elias.CountLessThan(offsets[500]) == 500
        && elias.CountLessThan(long.MaxValue) == 1000, "EliasFanoSequence count less than");
    Check(elias.Contains(offsets[777]) && !elias.Contains(offsets[777] + 1), "EliasFanoSequence contains");
    Check(elias.IndexOf(offsets[321]) == 321 && elias.IndexOf(-3) == -1, "EliasFanoSequence index of");
    Check(elias.TryGetLowerBound(offsets[10] + 1, out long successor) && successor == offsets[11],
        "EliasFanoSequence lower bound");
    Check(!elias.TryGetLowerBound(offsets[^1] + 1, out _), "EliasFanoSequence lower bound past the end");

    long decoded = 0;
    foreach (long value in elias) decoded += value;
    Check(decoded == offsets.Sum(), "EliasFanoSequence enumeration");

    var repeats = new EliasFanoSequence(new long[] { 4, 4, 4, 9 });
    Check(repeats.IndexOf(4) == 0 && repeats.CountLessThan(5) == 3, "EliasFanoSequence repeats");
    var none = new EliasFanoSequence(Array.Empty<long>());
    Check(none.Count == 0 && none.CountLessThan(1) == 0, "EliasFanoSequence empty sequence");
}

// FrozenSortedSet — immutable static B+ tree (S+ tree) over sorted, distinct integer keys. Exercise
// the build (sort, dedup, internal levels) over enough keys for three levels, the SIMD node count
// behind every search at int, the scalar node scan at Int128 (no hardware Vector128<Int128>), the
// T.MaxValue padding as a real key, the range slice, and the set algebra.
{
    int[] source = new int[3000];
    for (int i = 0; i < source.Length; i++) source[i] = (i * 7919 % 1500) * 3 - 2000;   // every key twice
    source[0] = int.MaxValue;
    var frozenSorted = new FrozenSortedSet<int>(source);

    Check(frozenSorted.Count == 1501 && frozenSorted.Depth == 3, "FrozenSortedSet count and depth");
    Check(frozenSorted.Min == -2000 && frozenSorted.Max == int.MaxValue, "FrozenSortedSet min and max");
    Check(frozenSorted.MemoryUsageInBytes >= 1501 * sizeof(int), "FrozenSortedSet memory usage");

    bool sortedOk = true;
    for (int i = 0; i < 1500; i++) sortedOk &= frozenSorted[i] == i * 3 - 2000;
    Check(sortedOk, "FrozenSortedSet indexer");

    Check(frozenSorted.Contains(1) && !frozenSorted.Contains(2) && frozenSorted.Contains(int.MaxValue)
        && !frozenSorted.Contains(int.MinValue), "FrozenSortedSet contains");
    Check(frozenSorted.IndexOf(-2000) == 0 && frozenSorted.IndexOf(int.MaxValue) == 1500
        && frozenSorted.IndexOf(0) == -1, "FrozenSortedSet index of");
    Check(frozenSorted.CountLessThan(int.MinValue) == 0 && frozenSorted.CountLessThan(2) == 668
        && frozenSorted.CountLessThan(int.MaxValue) == 1500, "FrozenSortedSet count less than");
    Check(frozenSorted.TryGetLowerBound(2, out int fsLower) && fsLower == 4
        && frozenSorted.TryGetUpperBound(4, out int fsUpper) && fsUpper == 7
        && !frozenSorted.TryGetUpperBound(int.MaxValue, out _), "FrozenSortedSet lower and upper bound");
    Check(frozenSorted.SliceRange(0, 10).SequenceEqual(new[] { 1, 4, 7 }), "FrozenSortedSet slice range");

    long fsSum = 0;
    foreach (int key in frozenSorted) fsSum += key;
    Check(fsSum == source.Distinct().Sum(k => (long)k), "FrozenSortedSet enumeration");

    Check(frozenSorted.IsSupersetOf(new[] { 1, 4, int.MaxValue }) && frozenSorted.Overlaps(new[] { 2, 4 })
        && frozenSorted.SetEquals(source) && frozenSorted.IsProperSubsetOf(source.Append(5))
        && !frozenSorted.IsSubsetOf(new[] { 1 }), "FrozenSortedSet set algebra");

    var wide = new FrozenSortedSet<Int128>(new[] { Int128.MaxValue, (Int128)5 << 80, -(Int128)1, (Int128)5 << 80, Int128.MinValue, 9 });
    Check(wide.Count == 5 && wide.Depth == 2 && wide.IndexOf(9) == 2, "FrozenSortedSet<Int128> build");
    Check(wide.Contains(Int128.MaxValue) && !wide.Contains(10) && wide.CountLessThan((Int128)5 << 80) == 3
        && wide.TryGetLowerBound(10, out Int128 wideLower) && wideLower == (Int128)5 << 80,
        "FrozenSortedSet<Int128> scalar search");

    var noKeys = new FrozenSortedSet<int>(Array.Empty<int>());
    Check(noKeys.Count == 0 && noKeys.Depth == 1 && !noKeys.Contains(0) && noKeys.CountLessThan(int.MaxValue) == 0,
        "FrozenSortedSet empty set");
}

// FrozenSortedMap — FrozenSortedSet's static B+ tree over the keys, with the values in a parallel array
// sorted alongside them. Exercise the build (sort keys with values, reject a duplicate) over enough
// keys for three levels, exact lookup, the floor / predecessor / ceiling arithmetic at both ends and at
// int.MaxValue (the padding value) as a real key, the index range, and the scalar search at Int128.
{
    var entries = new KeyValuePair<int, string>[1500];
    for (int i = 0; i < entries.Length; i++)
    {
        int key = (i * 7919 % 1499) * 3 - 2000;   // 0..1498 permuted, then 1499 -> int.MaxValue below
        entries[i] = new(key, "v" + key);
    }
    entries[^1] = new(int.MaxValue, "max");
    var sortedMap = new FrozenSortedMap<int, string>(entries);

    Check(sortedMap.Count == 1500 && sortedMap.Keys.Depth == 3, "FrozenSortedMap count and depth");
    Check(sortedMap[1] == "v1" && sortedMap[int.MaxValue] == "max" && !sortedMap.ContainsKey(2)
        && sortedMap.TryGetValue(-2000, out string? fsmMin) && fsmMin == "v-2000", "FrozenSortedMap lookup");
    Check(sortedMap.TryGetFloor(3, out var fsmFloor) && fsmFloor.Key == 1 && fsmFloor.Value == "v1"
        && !sortedMap.TryGetFloor(-2001, out _), "FrozenSortedMap floor");
    Check(sortedMap.TryGetPredecessor(1, out var fsmPred) && fsmPred.Key == -2
        && sortedMap.TryGetLowerBound(2, out var fsmCeil) && fsmCeil.Value == "v4"
        && sortedMap.TryGetUpperBound(4, out var fsmUp) && fsmUp.Key == 7
        && !sortedMap.TryGetUpperBound(int.MaxValue, out _), "FrozenSortedMap predecessor and bounds");
    Range fsmRange = sortedMap.GetIndexRange(0, 10);
    Check(sortedMap.Keys.AsSpan()[fsmRange].SequenceEqual(new[] { 1, 4, 7 })
        && sortedMap.Values[fsmRange].SequenceEqual(new[] { "v1", "v4", "v7" }), "FrozenSortedMap index range");
    Check(sortedMap.Min.Key == -2000 && sortedMap.Max.Value == "max" && sortedMap.IndexOfKey(int.MaxValue) == 1499
        && sortedMap.GetValueAtIndex(0) == "v-2000" && sortedMap.ContainsValue("max"), "FrozenSortedMap positional access");

    bool fsmDup = false;
    try { _ = new FrozenSortedMap<int, string>(new[] { new KeyValuePair<int, string>(1, "a"), new(1, "b") }); }
    catch (ArgumentException) { fsmDup = true; }
    Check(fsmDup, "FrozenSortedMap duplicate key");

    int fsmWalked = 0;
    foreach (KeyValuePair<int, string> entry in sortedMap) fsmWalked += entry.Value == "v" + entry.Key || entry.Key == int.MaxValue ? 1 : 0;
    Check(fsmWalked == 1500, "FrozenSortedMap enumeration");

    var wideMap = new FrozenSortedMap<Int128, int>(new[] { new KeyValuePair<Int128, int>(Int128.MaxValue, 1), new(-(Int128)1, 2), new((Int128)5 << 80, 3) });
    Check(wideMap[(Int128)5 << 80] == 3 && wideMap.TryGetFloor(0, out var wideFloor) && wideFloor.Value == 2,
        "FrozenSortedMap<Int128> scalar search");
}

// BitPackedArray — fixed-width unsigned integers packed end to end into 64-bit words.
// Exercise the branch-free straddling read and write at a width that does not divide 64,
// the streaming constructor pack, the bulk GetRange / SetRange paths, Fill, the width
// check, and the struct enumerator, at 20 bits and at the 64-bit edge where the two-step
// shifts are what keep a shift of 64 out of the generated code.
{
    var packed = new BitPackedArray(1000, 20);
    for (int i = 0; i < packed.Count; i++) packed[i] = (ulong)(i * 1009 % (1 << 20));
    bool packedOk = true;
    for (int i = 0; i < packed.Count; i++) packedOk &= packed[i] == (ulong)(i * 1009 % (1 << 20));
    Check(packedOk, "BitPackedArray indexer round trip");
    Check(packed.MemoryUsageInBytes == 2512 && packed.MaxValue == (1UL << 20) - 1,
        "BitPackedArray footprint and max value");

    var window = new ulong[16];
    packed.GetRange(100, window);
    Check(window[0] == packed[100] && window[15] == packed[115], "BitPackedArray GetRange");
    packed.SetRange(3, new ulong[] { 7, 8, 9 });
    Check(packed[3] == 7 && packed[5] == 9 && packed[6] == (ulong)(6 * 1009), "BitPackedArray SetRange");

    ulong enumerated = 0, indexed = 0;
    foreach (ulong value in packed) enumerated += value;
    for (int i = 0; i < packed.Count; i++) indexed += packed[i];
    Check(enumerated == indexed && enumerated > 0, "BitPackedArray enumeration");

    var wide = new BitPackedArray(new[] { ulong.MaxValue, 0UL, 1UL << 63 }, 64);
    Check(wide[0] == ulong.MaxValue && wide[1] == 0 && wide[2] == 1UL << 63, "BitPackedArray 64-bit width");
    wide.Fill(5);
    Check(wide.All(v => v == 5), "BitPackedArray fill");
    Check(BitPackedArray.BitsRequired(1_000_000) == 20 && BitPackedArray.BitsRequired(0) == 1,
        "BitPackedArray bits required");

    bool rejected = false;
    try { packed[0] = 1UL << 20; } catch (ArgumentOutOfRangeException) { rejected = true; }
    Check(rejected && packed[0] == 0, "BitPackedArray rejects a too-wide value");
}

// HyperLogLog — probabilistic cardinality estimator (no out-of-band slot; default(T)
// is an ordinary element, a null reference is mapped to a fixed base hash so the hasher
// is never called with null). Exercise Add / EstimateCardinality / Clear / UnionWith
// and the IEnumerable ctor across int / Guid / string instantiations so the AOT publish
// compiles the SplitMix64 avalanche, the LeadingZeroCount rank path, and the harmonic-
// mean estimate with linear-counting correction.
{
    var hll = new HyperLogLog<int, Int32WangNaiveHasher>();
    hll.Add(42);
    hll.Add(0); // zero is an ordinary element, not a sentinel
    hll.Add(42); // duplicate collapses
    Check(hll.EstimateCardinality() == 2, "HyperLogLog distinct count");
    Check(hll.Precision == HyperLogLog<int, Int32WangNaiveHasher>.DefaultPrecision,
        "HyperLogLog default precision");
    Check(hll.RegisterCount == 1 << 14, "HyperLogLog register count");
    Check(hll.StandardError > 0d, "HyperLogLog standard error");

    // Larger fill: estimate must land within a few standard errors of the truth.
    var big = new HyperLogLog<int, Int32WangNaiveHasher>();
    for (int i = 0; i < 50_000; i++) big.Add(i);
    long estimate = big.EstimateCardinality();
    double relErr = Math.Abs(estimate - 50_000) / 50_000.0;
    Check(relErr <= big.StandardError * 4 + 0.01, "HyperLogLog estimate within bound");

    // UnionWith merges two equal-precision estimators (disjoint streams).
    var other = new HyperLogLog<int, Int32WangNaiveHasher>();
    for (int i = 50_000; i < 100_000; i++) other.Add(i);
    big.UnionWith(other);
    long union = big.EstimateCardinality();
    Check(Math.Abs(union - 100_000) / 100_000.0 <= big.StandardError * 4 + 0.01,
        "HyperLogLog UnionWith");

    hll.Clear();
    Check(hll.EstimateCardinality() == 0, "HyperLogLog clear");

    // String elements via the IEnumerable ctor, plus the out-of-band null reference
    // (StringFnV1AHasher throws on null; HyperLogLog must not call it with null).
    var strHll = new HyperLogLog<string, StringFnV1AHasher>(new[] { "alice", "bob", "alice" });
    strHll.Add(null!);
    Check(strHll.EstimateCardinality() == 3, "HyperLogLog<string> ctor + null element");

    var guidHll = new HyperLogLog<Guid, GuidHasher>();
    guidHll.Add(Guid.Empty); // ordinary element, no out-of-band slot
    Check(guidHll.EstimateCardinality() == 1, "HyperLogLog<Guid> empty-guid element");
}

// SlidingHyperLogLog — windowed distinct count. Exercise Add / EstimateCardinality(since) /
// UnionWith / Clear and the null-reference path, so the AOT publish compiles the per-rank timestamp
// store, the walk-down query, and the estimator shared with HyperLogLog.
{
    var sliding = new SlidingHyperLogLog<int, Int32WangNaiveHasher>();
    for (int i = 0; i < 20_000; i++) sliding.Add(i, i);
    Check(sliding.Precision == SlidingHyperLogLog<int, Int32WangNaiveHasher>.DefaultPrecision,
        "SlidingHyperLogLog default precision");
    long lastHalf = sliding.EstimateCardinality(10_000);
    Check(Math.Abs(lastHalf - 10_000) / 10_000.0 <= sliding.StandardError * 4 + 0.01,
        "SlidingHyperLogLog windowed estimate within bound");
    Check(sliding.EstimateCardinality(20_000) == 0, "SlidingHyperLogLog empty window");

    var plain = new HyperLogLog<int, Int32WangNaiveHasher>(sliding.Precision);
    for (int i = 10_000; i < 20_000; i++) plain.Add(i);
    Check(plain.EstimateCardinality() == lastHalf, "SlidingHyperLogLog matches HyperLogLog of the window");

    var later = new SlidingHyperLogLog<int, Int32WangNaiveHasher>();
    later.Add(7, 30_000);
    sliding.UnionWith(later);
    Check(sliding.EstimateCardinality(25_000) == 1, "SlidingHyperLogLog UnionWith");

    var strSliding = new SlidingHyperLogLog<string, StringFnV1AHasher>();
    strSliding.Add("alice", 1);
    strSliding.Add(null!, 2);
    Check(strSliding.EstimateCardinality(2) == 1, "SlidingHyperLogLog<string> null element");

    sliding.Clear();
    Check(sliding.EstimateCardinality() == 0, "SlidingHyperLogLog clear");
}

// MinHashSketch — Jaccard-similarity sketch (no out-of-band slot; default(T) is an
// ordinary element, a null reference is mapped to a fixed base hash so the hasher is never
// called with null). Exercise Add / EstimateJaccard / UnionWith / Clear / IsEmpty and the
// IEnumerable ctor across int / string / long-with-64-bit-hasher instantiations so the AOT
// publish compiles both Hash64 arms, the register fill, and the matched-register estimator.
{
    var a = new MinHashSketch<int, Int32WangNaiveHasher>();
    var b = new MinHashSketch<int, Int32WangNaiveHasher>();
    Check(a.IsEmpty && a.EstimateJaccard(b) == 1d, "MinHashSketch two empty sketches");
    Check(a.Precision == MinHashSketch<int, Int32WangNaiveHasher>.DefaultPrecision,
        "MinHashSketch default precision");
    Check(a.RegisterCount == 1 << 8, "MinHashSketch register count");

    // [0, 20000) against [10000, 30000): J = 1/3.
    for (int i = 0; i < 20_000; i++) a.Add(i);
    for (int i = 10_000; i < 30_000; i++) b.Add(i);
    double j = a.EstimateJaccard(b);
    Check(Math.Abs(j - 1d / 3d) <= a.StandardError * 4, "MinHashSketch estimate within bound");

    var direct = new MinHashSketch<int, Int32WangNaiveHasher>(Enumerable.Range(0, 30_000));
    a.UnionWith(b);
    Check(a.EstimateJaccard(direct) == 1d, "MinHashSketch UnionWith");

    a.Clear();
    Check(a.IsEmpty && a.EstimateJaccard(b) == 0d, "MinHashSketch clear");

    var strA = new MinHashSketch<string, StringFnV1AHasher>(new[] { "alice", "bob" });
    var strB = new MinHashSketch<string, StringFnV1AHasher>(new[] { "bob", "alice", "alice" });
    strA.Add(null!);
    strB.Add(null!);
    Check(strA.EstimateJaccard(strB) == 1d, "MinHashSketch<string> ctor + null element");

    var longA = new MinHashSketch<long, Int64WangHasher>(10);
    var longB = new MinHashSketch<long, Int64WangHasher>(10);
    for (long i = 0; i < 10_000; i++) { longA.Add(i); longB.Add(i + 1_000_000); }
    Check(longA.EstimateJaccard(longB) == 0d, "MinHashSketch with a 64-bit hasher");
}

// ThetaSketch / CompactThetaSketch — KMV distinct-count sketch with set expressions (no
// out-of-band slot; default(T) is an ordinary element, a null reference is mapped to a fixed
// hash). Exercise exact mode, the growth and rebuild into estimation mode, UnionWith over both
// operand types, Compact and the three set operations, the bounds and Clear across int / string /
// long-with-64-bit-hasher instantiations so the AOT publish compiles both Hash64 arms.
{
    var a = new ThetaSketch<int, Int32WangNaiveHasher>();
    Check(a.IsEmpty && a.EstimateCardinality() == 0d && a.Theta == 1d, "ThetaSketch empty");
    Check(a.Precision == ThetaSketch<int, Int32WangNaiveHasher>.DefaultPrecision && a.NominalEntries == 4096,
        "ThetaSketch default precision");

    for (int i = 0; i < 1_000; i++) a.Add(i);
    Check(!a.IsEstimationMode && a.EstimateCardinality() == 1_000d, "ThetaSketch exact mode");

    var big = new ThetaSketch<int, Int32WangNaiveHasher>(Enumerable.Range(0, 200_000), 10);
    Check(big.IsEstimationMode && Math.Abs(big.EstimateCardinality() - 200_000) <= 200_000 * big.StandardError * 4,
        "ThetaSketch estimate within bound");
    Check(big.GetLowerBound(2) <= 200_000 && big.GetUpperBound(2) >= 200_000, "ThetaSketch bounds");

    var other = new ThetaSketch<int, Int32WangNaiveHasher>(Enumerable.Range(500, 1_000));
    var both = CompactThetaSketch<int, Int32WangNaiveHasher>.Intersect(a.Compact(), other.Compact());
    var onlyA = CompactThetaSketch<int, Int32WangNaiveHasher>.Except(a.Compact(), other.Compact());
    var either = CompactThetaSketch<int, Int32WangNaiveHasher>.Union(a.Compact(), other.Compact());
    Check(both.EstimateCardinality() == 500d && onlyA.EstimateCardinality() == 500d && either.EstimateCardinality() == 1_500d,
        "ThetaSketch set expressions");

    a.UnionWith(other);
    Check(a.EstimateCardinality() == 1_500d, "ThetaSketch UnionWith");
    var c = new ThetaSketch<int, Int32WangNaiveHasher>();
    c.UnionWith(both);
    Check(c.EstimateCardinality() == 500d, "ThetaSketch UnionWith(compact)");

    a.Clear();
    Check(a.IsEmpty, "ThetaSketch clear");

    var str = new ThetaSketch<string, StringFnV1AHasher>(new[] { "alice", "bob", "alice" });
    str.Add(null!);
    Check(str.EstimateCardinality() == 3d, "ThetaSketch<string> ctor + null element");

    var longSketch = new ThetaSketch<long, Int64WangHasher>(8);
    for (long i = 0; i < 100_000; i++) longSketch.Add(i);
    Check(Math.Abs(longSketch.EstimateCardinality() - 100_000) <= 100_000 * longSketch.StandardError * 4,
        "ThetaSketch with a 64-bit hasher");
}

// HnswIndex — approximate nearest neighbours over float vectors. Build under all three shipped metrics so the
// AOT publish compiles each struct specialization of the search, the neighbour re-selection and the Vector<float>
// distance loops; then the span and array Search overloads, GetVector, the indexer, the struct enumerator and Clear.
{
    var points = new HnswIndex<string, SquaredEuclideanDistance>(dimension: 3, m: 4);
    for (int i = 0; i < 200; i++)
        points.Add(new float[] { i % 10, i / 10 % 10, i / 100 }, "p" + i);
    var nearest = points.Search(new float[] { 4.1f, 2.0f, 1.0f }, 3);
    Check(nearest.Length == 3 && nearest[0].Value == "p124" && nearest[0].Distance < 0.02f, "HnswIndex Search");
    var span = new HnswMatch<string>[2];
    Check(points.Search(new float[] { 0, 0, 0 }, span) == 2 && span[0].Id == 0, "HnswIndex span Search");
    Check(points.GetVector(124)[0] == 4f && points[124] == "p124", "HnswIndex GetVector / indexer");
    int values = 0;
    foreach (string value in points) values++;
    Check(values == 200, "HnswIndex enumeration");
    points.Clear();
    Check(points.Count == 0 && points.Search(new float[3], 1).Length == 0, "HnswIndex Clear");

    var cosine = new HnswIndex<int, CosineDistance>(dimension: 20);
    var unit = new HnswIndex<int, DotProductDistance>(dimension: 20);
    var rng = new Random(5);
    for (int i = 0; i < 300; i++)
    {
        var v = new float[20];
        for (int j = 0; j < 20; j++) v[j] = (float)rng.NextDouble() - 0.5f;
        cosine.Add(v, i);
        float norm = MathF.Sqrt(v.Sum(x => x * x));
        unit.Add(v.Select(x => x / norm).ToArray(), i);
    }
    float[] probe = cosine.GetVector(42).ToArray();
    Check(cosine.Search(probe, 1)[0].Id == 42, "HnswIndex<CosineDistance>");
    Check(unit.Search(unit.GetVector(42), 1)[0].Id == 42, "HnswIndex<DotProductDistance>");
}

// HammingIndex — exact near-duplicate search over 64-bit fingerprints. Add, the five queries, Remove (which moves
// the last entry), the struct enumerator and Clear, under a value-type and a reference-type TValue so the AOT
// publish compiles both the probe loops and the value-clearing paths.
{
    var index = new HammingIndex<string>(maxDistance: 3);
    for (int i = 0; i < 500; i++)
        index.Add(unchecked((ulong)i * 0x9E3779B97F4A7C15UL), "f" + i);
    ulong stored = unchecked(42UL * 0x9E3779B97F4A7C15UL);
    ulong near = stored ^ 0b1011UL;
    Check(index.CountWithin(near, 3) == 1 && index.ContainsWithin(near, 3) && !index.ContainsWithin(near, 2),
        "HammingIndex CountWithin / ContainsWithin");
    Check(index.GetWithin(near, 3)[0].Value == "f42" && index.GetWithin(near, 3)[0].Distance == 3, "HammingIndex GetWithin");
    var buffer = new HammingMatch<string>[2];
    Check(index.CopyWithin(stored, 0, buffer) == 1 && buffer[0].Fingerprint == stored, "HammingIndex CopyWithin");
    Check(index.TryFindNearest(near, out var nearest) && nearest.Value == "f42", "HammingIndex TryFindNearest");
    Check(index.Remove(0, "f0") && !index.Remove(0, "f0") && index.Count == 499, "HammingIndex Remove");
    int entries = 0;
    foreach (var entry in index) entries++;
    Check(entries == 499, "HammingIndex enumeration");
    index.Clear();
    Check(index.Count == 0 && !index.ContainsWithin(near, 3), "HammingIndex Clear");

    var exact = new HammingIndex<int>(maxDistance: 0);
    exact.Add(ulong.MaxValue, 1);
    Check(exact.CountWithin(ulong.MaxValue, 0) == 1 && exact.CountWithin(0, 0) == 0, "HammingIndex<int> MaxDistance 0");
}

// InvertibleBloomFilter — set reconciliation over ulong keys. Exercise both constructors, Add / Remove /
// Subtract / TryDecode (success and failure), IsEmpty, Clear, RecommendedCellCount and the
// WriteTo / ToArray / ReadFrom wire format, so the AOT publish compiles the pooled peel and the
// little-endian reader and writer.
{
    ulong[] server = Enumerable.Range(0, 5_000).Select(i => (ulong)i).ToArray();
    ulong[] client = server.Where(k => k % 500 != 0).Append(99_999UL).ToArray();
    int cells = InvertibleBloomFilter.RecommendedCellCount(20);
    Check(cells == 62, "InvertibleBloomFilter RecommendedCellCount");

    var a = new InvertibleBloomFilter(server, cells);
    var b = InvertibleBloomFilter.ReadFrom(new InvertibleBloomFilter(client, cells).ToArray());
    Check(b.CellCount == a.CellCount && b.HashCount == 4 && b.Seed == InvertibleBloomFilter.DefaultSeed,
        "InvertibleBloomFilter wire round trip shape");
    a.Subtract(b);

    var missing = new List<ulong>();
    var extra = new List<ulong>();
    Check(a.TryDecode(missing, extra) && missing.Count == 10 && extra.Count == 1 && extra[0] == 99_999UL,
        "InvertibleBloomFilter reconcile");

    var overfull = new InvertibleBloomFilter(9, 3);
    for (ulong k = 0; k < 100; k++) overfull.Add(k);
    Check(!overfull.TryDecode(missing, extra) && missing.Count == 10, "InvertibleBloomFilter decode failure");

    byte[] buffer = new byte[overfull.SerializedSize];
    Check(overfull.WriteTo(buffer) == buffer.Length, "InvertibleBloomFilter WriteTo");
    overfull.Clear();
    overfull.Add(7);
    overfull.Remove(7);
    Check(overfull.IsEmpty, "InvertibleBloomFilter Clear / Add / Remove");
}

// MinHashLshIndex — banded LSH over MinHashSketch. Exercise both constructors (the threshold one
// runs the parameter search), Add / TryAdd / Remove / ContainsKey / Clear, both Query overloads,
// densification of a sparse sketch, and the struct enumerator, over int and string keys so the AOT
// publish compiles the band hashing, the rented-scratch paths and the bucket chains.
{
    var index = new MinHashLshIndex<string, int, Int32WangNaiveHasher>(0.5);
    var (bands, rows) = MinHashLshIndex<string, int, Int32WangNaiveHasher>.GetOptimalParameters(0.5, 8);
    Check(index.BandCount == bands && index.RowsPerBand == rows, "MinHashLshIndex threshold ctor");

    var doc = new MinHashSketch<int, Int32WangNaiveHasher>(Enumerable.Range(0, 1_000));
    var edit = new MinHashSketch<int, Int32WangNaiveHasher>(Enumerable.Range(50, 1_000));
    var other = new MinHashSketch<int, Int32WangNaiveHasher>(Enumerable.Range(10_000, 1_000));
    index.Add("doc", doc);
    Check(index.TryAdd("edit", edit) && !index.TryAdd("edit", edit), "MinHashLshIndex TryAdd");
    index.Add("other", other);

    List<string> found = index.Query(doc);
    Check(found.Contains("doc") && found.Contains("edit") && !found.Contains("other"), "MinHashLshIndex Query");

    var tiny = new MinHashSketch<int, Int32WangNaiveHasher>(new[] { 7, 8 });
    index.Add("tiny", tiny);
    var appended = new List<string>();
    Check(index.Query(tiny, appended) == 1 && appended[0] == "tiny", "MinHashLshIndex densified small set");

    Check(index.Remove("edit") && !index.ContainsKey("edit") && index.Count == 3, "MinHashLshIndex Remove");
    int keys = 0;
    foreach (string key in index) keys++;
    Check(keys == 3, "MinHashLshIndex enumeration");
    index.Clear();
    Check(index.Count == 0 && index.Query(doc).Count == 0, "MinHashLshIndex Clear");

    // Many one-row bands over a large sketch: every scratch buffer is rented.
    var wide = new MinHashLshIndex<int, int, Int32WangNaiveHasher>(1024, 1, precision: 10);
    var sparse = new MinHashSketch<int, Int32WangNaiveHasher>(Enumerable.Range(0, 30), 10);
    wide.Add(1, sparse);
    Check(wide.Query(sparse).Count == 1 && wide.CandidateProbability(1d) == 1d, "MinHashLshIndex rented scratch");
}

// CountMinSketch — probabilistic frequency estimator (no out-of-band slot; default(T)
// is an ordinary element, a null reference is mapped to a fixed base hash so the hasher
// is never called with null). Exercise Add / Add(count) / EstimateCount / Clear /
// UnionWith and the IEnumerable ctor across int / Guid / string instantiations so the
// AOT publish compiles the SplitMix64 avalanche and the double-hashing column probe.
{
    var cms = new CountMinSketch<int, Int32WangNaiveHasher>();
    cms.Add(42, 5);
    cms.Add(0, 3); // zero is an ordinary element, not a sentinel
    cms.Add(42);   // 42 now totals 6
    Check(cms.EstimateCount(42) >= 6, "CountMinSketch never underestimates");
    Check(cms.EstimateCount(0) >= 3, "CountMinSketch zero-element count");
    Check(cms.TotalCount == 9, "CountMinSketch total count");
    Check(cms.Width >= 4 && (cms.Width & (cms.Width - 1)) == 0, "CountMinSketch power-of-two width");
    Check(cms.Depth >= 1, "CountMinSketch positive depth");

    // No underestimates across a larger skewed fill.
    var big = new CountMinSketch<int, Int32WangNaiveHasher>(0.001, 0.01);
    var truth = new Dictionary<int, long>();
    for (int i = 0; i < 50_000; i++)
    {
        int key = i % 500;
        big.Add(key);
        truth[key] = truth.GetValueOrDefault(key) + 1;
    }
    bool noUnderestimate = true;
    foreach (var (key, count) in truth)
        noUnderestimate &= big.EstimateCount(key) >= count;
    Check(noUnderestimate, "CountMinSketch no underestimates over a large fill");

    // UnionWith merges two equally-sized sketches.
    var other = new CountMinSketch<int, Int32WangNaiveHasher>();
    other.Add(99999, 4);
    cms.UnionWith(other);
    Check(cms.EstimateCount(99999) >= 4, "CountMinSketch UnionWith");

    cms.Clear();
    Check(cms.TotalCount == 0 && cms.EstimateCount(42) == 0, "CountMinSketch clear");

    // String elements via the IEnumerable ctor, plus the out-of-band null reference
    // (StringFnV1AHasher throws on null; CountMinSketch must not call it with null).
    var strCms = new CountMinSketch<string, StringFnV1AHasher>(new[] { "alice", "alice", "bob" });
    strCms.Add(null!);
    Check(strCms.EstimateCount("alice") >= 2 && strCms.EstimateCount(null!) >= 1,
        "CountMinSketch<string> ctor + null element");

    var guidCms = new CountMinSketch<Guid, GuidHasher>();
    guidCms.Add(Guid.Empty, 2); // ordinary element, no out-of-band slot
    Check(guidCms.EstimateCount(Guid.Empty) >= 2, "CountMinSketch<Guid> empty-guid element");
}

// TopKSketch — Space-Saving heavy-hitter sketch, and the one uncovered type with no sibling to stand in
// for it. Two things are ILC-specific. It closes CelerityDictionary<T, int, THasher> internally, so the
// element index is an instantiation the sketch drags in rather than one the caller names. And GetTopK
// sorts a TopKEntry<T>[] through a Comparison<T> delegate, which the AOT compiler has to generate a
// sort helper for per element type instead of sharing one. Exercise the monitor fill, the eviction that
// hands the newcomer the evicted count as its error floor, both sifts, the ranking, Clear and the ctor.
{
    var top = new TopKSketch<int, Int32WangNaiveHasher>(capacity: 8);
    for (int i = 0; i < 1_000; i++)
    {
        top.Add(1);                        // the runaway heavy hitter — never the heap minimum
        if (i % 2 == 0) top.Add(2);        // a distant second
        top.Add(100 + i);                  // a long tail that evicts a monitor on every iteration
    }

    Check(top.Capacity == 8 && top.Count == 8, "TopKSketch fills its monitors");
    Check(top.TotalCount == 1_000 + 500 + 1_000, "TopKSketch total count");
    Check(top.TryGetCount(1, out long heavy, out long heavyError) && heavy >= 1_000 && heavyError == 0,
        "TopKSketch never underestimates a monitor it never evicted");
    Check(!top.TryGetCount(-1, out long absent, out _) && absent == 0, "TopKSketch reports an unmonitored element");

    var ranked = top.GetTopK();
    Check(ranked.Length == 8 && ranked[0].Element == 1, "TopKSketch.GetTopK ranks the heaviest first");
    Check(ranked[0].Count >= ranked[^1].Count, "TopKSketch.GetTopK is count-descending");
    Check(ranked[^1].Error > 0, "TopKSketch evicted monitors carry an error floor");
    Check(top.GetTopK(2).Length == 2 && top.GetTopK(0).Length == 0, "TopKSketch.GetTopK(count) truncates");

    top.Clear();
    Check(top.Count == 0 && top.TotalCount == 0 && !top.TryGetCount(1, out _, out _), "TopKSketch clear");

    // Reference-typed elements through the IEnumerable ctor. The element index is a CelerityDictionary,
    // which keeps a null key out-of-band, so the hasher is never called with null.
    var words = new TopKSketch<string, StringMurmur3Hasher>(new[] { "alice", "alice", "bob" }, capacity: 4);
    words.Add(null!);
    Check(words.TryGetCount("alice", out long aliceCount, out _) && aliceCount >= 2,
        "TopKSketch<string> IEnumerable ctor");
    Check(words.GetTopK(1)[0].Element == "alice", "TopKSketch<string> top entry");
    Check(words.TryGetCount(null!, out long nullCount, out _) && nullCount >= 1, "TopKSketch<string> null element");

    var guids = new TopKSketch<Guid, GuidHasher>(capacity: 2);
    guids.Add(Guid.Empty, 5);
    Check(guids.TryGetCount(Guid.Empty, out long emptyCount, out _) && emptyCount == 5,
        "TopKSketch<Guid> empty-guid element");
}

// FastUtils.FastMod / FastDiv (#191) — Lemire reciprocal modulo / division, 32- and 64-bit.
// Forces the BigMul / UInt128 reciprocal paths to compile under Native AOT and confirms they
// reproduce the built-in operators on the native runtime.
{
    const uint d32 = 1000u;
    ulong m32 = FastUtils.GetFastModMultiplier(d32);
    bool ok32 = true;
    for (uint value = 0; value < 50_000; value++)
    {
        if (FastUtils.FastMod(value, d32, m32) != value % d32) { ok32 = false; break; }
        if (FastUtils.FastDiv(value, m32) != value / d32) { ok32 = false; break; }
    }
    Check(ok32, "FastUtils.FastMod/FastDiv (32-bit) match operators");

    const ulong d64 = 1_000_000_007UL;
    UInt128 m64 = FastUtils.GetFastModMultiplier(d64);
    ulong[] samples64 = { 0, 1, d64 - 1, d64, d64 + 1, 123_456_789_012_345UL, ulong.MaxValue };
    bool ok64 = true;
    foreach (ulong value in samples64)
    {
        if (FastUtils.FastMod(value, d64, m64) != value % d64) { ok64 = false; break; }
        if (FastUtils.FastDiv(value, m64) != value / d64) { ok64 = false; break; }
    }
    Check(ok64, "FastUtils.FastMod/FastDiv (64-bit) match operators");
}

// FastUtils.MinTableSizeFor + EnsureCapacity / TrimExcess (#231) — the capacity-management surface.
// Compiles the new sizing primitive and the shared Resize(int) re-size paths under Native AOT.
{
    Check(FastUtils.MinTableSizeFor(0, 0.75f) == 1, "MinTableSizeFor(0) == 1");
    int sized = FastUtils.MinTableSizeFor(1000, 0.75f);
    Check((sized & (sized - 1)) == 0 && (int)(sized * 0.75f) >= 1000, "MinTableSizeFor(1000) admits 1000");

    var dict = new IntDictionary<int>();
    int reported = dict.EnsureCapacity(500);
    Check(reported >= 500, "IntDictionary.EnsureCapacity grows");
    for (int i = 1; i <= 500; i++) dict[i] = i * 2;
    for (int i = 11; i <= 500; i++) dict.Remove(i);
    dict.TrimExcess();
    bool dictOk = dict.Count == 10;
    for (int i = 1; i <= 10; i++) if (!dict.TryGetValue(i, out int dv) || dv != i * 2) dictOk = false;
    Check(dictOk, "IntDictionary EnsureCapacity/TrimExcess round-trip");

    var set = new CeleritySet<string, StringFnV1AHasher>();
    set.EnsureCapacity(200);
    for (int i = 0; i < 200; i++) set.Add($"s{i}");
    set.TrimExcess();
    Check(set.Count == 200 && set.Contains("s199"), "CeleritySet EnsureCapacity/TrimExcess round-trip");
}

// Struct PRNG suite (#192) — value-type, allocation-free, seed-deterministic generators. Exercise every
// generator's NextUInt64 plus the constrained-generic RandomSourceExtensions surface (NextUInt32 /
// NextDouble / NextSingle / NextBool / bounded NextInt / NextInt64 / NextBytes) and a generic algorithm
// driven through the `where TRng : struct, IRandomSource` path, so the Native AOT publish compiles each
// generic instantiation (the SplitMix64 seeding, the UInt128 wyrand fold, and the Lemire bounded range).
{
    static void ExerciseRng<TRng>(TRng seeded, string name, ref int fails) where TRng : struct, IRandomSource
    {
        // Determinism: a fresh copy from the same state reproduces the stream.
        var a = seeded;
        var b = seeded;
        bool deterministic = true;
        for (int i = 0; i < 100; i++)
            if (a.NextUInt64() != b.NextUInt64()) deterministic = false;
        if (!deterministic) { Console.Error.WriteLine($"FAIL: {name} NextUInt64 determinism"); fails++; }

        var rng = seeded;
        bool ranges = true;
        for (int i = 0; i < 10_000; i++)
        {
            if (rng.NextDouble() is < 0.0 or >= 1.0) ranges = false;
            if (rng.NextSingle() is < 0.0f or >= 1.0f) ranges = false;
            int bounded = rng.NextInt(1, 7);
            if (bounded is < 1 or > 6) ranges = false;
            long bounded64 = rng.NextInt64(-1_000_000_000L, 1_000_000_000L);
            if (bounded64 is < -1_000_000_000L or >= 1_000_000_000L) ranges = false;
            rng.NextBool();
            rng.NextUInt32();
        }
        if (!ranges) { Console.Error.WriteLine($"FAIL: {name} derived-range"); fails++; }

        Span<byte> buf = stackalloc byte[21];
        rng.NextBytes(buf);

        // Generic Fisher-Yates shuffle through the constrained-generic path yields a permutation.
        var shuffleRng = seeded;
        var arr = new int[64];
        for (int i = 0; i < arr.Length; i++) arr[i] = i;
        for (int i = arr.Length - 1; i > 0; i--)
        {
            int j = shuffleRng.NextInt(i + 1);
            (arr[i], arr[j]) = (arr[j], arr[i]);
        }
        Array.Sort(arr);
        bool permutation = true;
        for (int i = 0; i < arr.Length; i++) if (arr[i] != i) permutation = false;
        if (!permutation) { Console.Error.WriteLine($"FAIL: {name} generic shuffle permutation"); fails++; }
    }

    ExerciseRng(new SplitMix64(0xABCDEF), nameof(SplitMix64), ref failures);
    ExerciseRng(new Xoshiro256StarStar(0xABCDEF), nameof(Xoshiro256StarStar), ref failures);
    ExerciseRng(new Xoroshiro128Plus(0xABCDEF), nameof(Xoroshiro128Plus), ref failures);
    ExerciseRng(new WyRand(0xABCDEF), nameof(WyRand), ref failures);
    ExerciseRng(new Pcg32(0xABCDEF), nameof(Pcg32), ref failures);

    // Pcg32's native 32-bit output and independent-stream feature.
    var pcgStreamA = new Pcg32(42, 1);
    var pcgStreamB = new Pcg32(42, 2);
    Check(pcgStreamA.NextUInt32() != pcgStreamB.NextUInt32(), "Pcg32 independent streams differ");
}

// VarInt codec (#193) — span-based LEB128 (uint/ulong) + zig-zag (int/long). Forces the
// BitOperations length path, the bounds-safe write/read loops, and the zig-zag transforms to
// compile under Native AOT and confirms they round-trip on the native runtime, including the
// 10-byte ulong.MaxValue case and the short-buffer / truncated failure paths.
{
    Span<byte> buf = stackalloc byte[VarInt.MaxVarIntLength64];

    // Unsigned round-trip across length classes.
    ulong[] unsigned = { 0, 1, 127, 128, 300, uint.MaxValue, 1UL << 56, ulong.MaxValue };
    bool uOk = true;
    foreach (ulong value in unsigned)
    {
        if (!VarInt.TryWriteVarInt(buf, value, out int written)) { uOk = false; break; }
        if (written != VarInt.VarIntLength(value)) { uOk = false; break; }
        if (!VarInt.TryReadVarInt(buf, out ulong read, out int consumed) || read != value || consumed != written)
        { uOk = false; break; }
    }
    Check(uOk, "VarInt unsigned LEB128 round-trip");

    // Signed (zig-zag) round-trip including the extremes.
    long[] signed = { 0, -1, 1, -2, 2, long.MaxValue, long.MinValue };
    bool sOk = true;
    foreach (long value in signed)
    {
        if (!VarInt.TryWriteVarInt(buf, value, out int written)) { sOk = false; break; }
        if (!VarInt.TryReadVarInt(buf, out long read, out int consumed) || read != value || consumed != written)
        { sOk = false; break; }
    }
    Check(sOk, "VarInt signed zig-zag round-trip");

    // Bounds safety: a too-small destination and a truncated source both fail without throwing.
    Span<byte> tiny = stackalloc byte[1];
    Check(!VarInt.TryWriteVarInt(tiny, 300u, out int w) && w == 0, "VarInt short-buffer write fails");
    ReadOnlySpan<byte> truncated = stackalloc byte[] { 0x80 };
    Check(!VarInt.TryReadVarInt(truncated, out uint _, out int r) && r == 0, "VarInt truncated read fails");
}

// MortonCurve / HilbertCurve (#369) — the space-filling-curve codecs. Forces the magic-number bit spread
// and Skilling's branchless, register-resident transpose transform to compile under Native AOT, and confirms on the
// native runtime that both curves round-trip in 2-D and 3-D, that the 3-D forms leave the top bit clear,
// that the domain guard still throws, and that Hilbert's adjacency guarantee holds.
{
    (uint X, uint Y)[] points = { (0, 0), (1, 0), (0, 1), (3, 5), (uint.MaxValue, 0), (0, uint.MaxValue), (uint.MaxValue, uint.MaxValue) };

    bool mOk = true;
    foreach (var (x, y) in points)
    {
        if (MortonCurve.Decode2D(MortonCurve.Encode2D(x, y)) != (x, y)) { mOk = false; break; }
        if (HilbertCurve.Decode2D(HilbertCurve.Encode2D(x, y)) != (x, y)) { mOk = false; break; }
    }
    Check(mOk, "MortonCurve / HilbertCurve 2-D round-trip");
    Check(MortonCurve.Encode2D(3, 5) == 39, "MortonCurve.Encode2D interleaves as documented");
    Check(HilbertCurve.Decode2D(2) == (1u, 1u), "HilbertCurve traces the textbook order-2 curve");

    const uint Max3D = MortonCurve.MaxCoordinate3D;
    (uint X, uint Y, uint Z)[] cells = { (0, 0, 0), (1, 2, 3), (Max3D, 0, 0), (Max3D, Max3D, Max3D) };

    bool cOk = true;
    foreach (var (x, y, z) in cells)
    {
        ulong m = MortonCurve.Encode3D(x, y, z);
        ulong h = HilbertCurve.Encode3D(x, y, z);
        if (m >= 1UL << 63 || h >= 1UL << 63) { cOk = false; break; }
        if (MortonCurve.Decode3D(m) != (x, y, z) || HilbertCurve.Decode3D(h) != (x, y, z)) { cOk = false; break; }
    }
    Check(cOk, "MortonCurve / HilbertCurve 3-D round-trip inside the 21-bit domain");

    bool guarded = false;
    try { MortonCurve.Encode3D(Max3D + 1, 0, 0); }
    catch (ArgumentOutOfRangeException) { guarded = true; }
    Check(guarded, "MortonCurve.Encode3D rejects an out-of-domain coordinate");

    // Adjacency: stepping the Hilbert index moves exactly one cell along exactly one axis.
    bool adjacent = true;
    var (px, py) = HilbertCurve.Decode2D(0);
    for (ulong i = 1; i <= 256; i++)
    {
        var (nx, ny) = HilbertCurve.Decode2D(i);
        if (Math.Abs((long)nx - px) + Math.Abs((long)ny - py) != 1) { adjacent = false; break; }
        (px, py) = (nx, ny);
    }
    Check(adjacent, "HilbertCurve consecutive indices are neighbouring cells");
}

// BitWriter / BitReader — sequential sub-byte bit I/O. Forces the ref-struct cursors, the LSB-first
// clear-then-set write loop, the multi-byte-straddling field path, and the bounds-safe failure paths to
// compile under Native AOT and confirms a mixed-width field record round-trips on the native runtime.
{
    // A record of odd-width fields totalling 64 bits → exactly 8 bytes.
    (ulong Value, int Bits)[] fields = { (5, 3), (3000, 12), (1, 1), (0xABCDE, 20), (0x0FFFFFFF, 28) };
    Span<byte> buf = stackalloc byte[BitWriter.ByteCount(64)];

    var writer = new BitWriter(buf);
    bool wOk = true;
    foreach (var (value, bits) in fields)
        if (!writer.TryWriteBits(value, bits)) { wOk = false; break; }
    wOk &= writer.BitsWritten == 64 && writer.BytesWritten == 8;
    Check(wOk, "BitWriter mixed-width field pack");

    var reader = new BitReader(buf);
    bool rOk = true;
    foreach (var (value, bits) in fields)
        if (!reader.TryReadBits(bits, out ulong read) || read != value) { rOk = false; break; }
    Check(rOk, "BitReader mixed-width field round-trip");

    // Bounds safety: a field that overflows the buffer fails without advancing; a full read is exhausted.
    Span<byte> one = stackalloc byte[1];
    var w2 = new BitWriter(one);
    Check(w2.TryWriteBits(0b111, 3) && !w2.TryWriteBits(0b111111, 6) && w2.BitsWritten == 3,
        "BitWriter refuses an overfull field without mutating");
}

// FastGuid (#195) — non-crypto v4 + RFC 9562 big-endian v7 from a struct PRNG, and the strictly monotonic
// GuidV7Generator. Forces the ref-generic CreateVersion4 / CreateVersion7 instantiations and the mutable
// monotonic-counter struct to compile under Native AOT, and confirms version / variant bits, the big-endian
// timestamp placement, and same-millisecond monotonicity hold on the native runtime.
{
    // ToString("N") renders the GUID fields most-significant-first, so its 32 hex digits are the big-endian
    // byte sequence — the lens used to read the version / variant nibbles and the timestamp prefix.
    static int VersionNibble(Guid g) => Convert.ToInt32(g.ToString("N").Substring(12, 1), 16);
    static int VariantNibble(Guid g) => Convert.ToInt32(g.ToString("N").Substring(16, 1), 16);

    var rng = new Xoshiro256StarStar(0xABCDEF);

    Guid v4 = FastGuid.CreateVersion4(ref rng);
    Check(VersionNibble(v4) == 4 && (VariantNibble(v4) & 0xC) == 0x8, "FastGuid v4 version/variant bits");

    const long ms = 0x010203040506L;
    Guid v7 = FastGuid.CreateVersion7(ref rng, ms);
    Check(VersionNibble(v7) == 7 && (VariantNibble(v7) & 0xC) == 0x8, "FastGuid v7 version/variant bits");
    Check(v7.ToString("N").StartsWith("010203040506"), "FastGuid v7 big-endian timestamp prefix");

    // Distinctness across a v4 burst.
    var v4Seen = new HashSet<Guid>();
    bool v4Distinct = true;
    for (int i = 0; i < 1000; i++) v4Distinct &= v4Seen.Add(FastGuid.CreateVersion4(ref rng));
    Check(v4Distinct, "FastGuid v4 distinct over a burst");

    // Strict monotonicity of the generator within a single millisecond and across counter overflow.
    var gen = new GuidV7Generator<WyRand>(new WyRand(0xABCDEF));
    Guid prev = gen.Next(ms);
    bool monotonic = true;
    for (int i = 0; i < 20_000; i++)
    {
        Guid cur = gen.Next(ms);
        if (string.CompareOrdinal(prev.ToString("N"), cur.ToString("N")) >= 0) { monotonic = false; break; }
        prev = cur;
    }
    Check(monotonic, "GuidV7Generator strictly monotonic within one millisecond (incl. counter overflow)");
}

// FastUtils.CountDigits / Log10 (#194) — base-10 digit count via Log2 (LZCNT) + magic table (32-bit)
// and a comparison ladder (64-bit), plus magnitude-only signed overloads and the integer Log10. Forces
// the BitOperations.Log2 / table-lookup paths to compile under Native AOT and confirms they reproduce
// value.ToString().Length on the native runtime, including the int/long MinValue magnitude edge cases.
{
    bool ok32 = true;
    for (uint value = 0; value < 50_000; value++)
        if (FastUtils.CountDigits(value) != value.ToString().Length) { ok32 = false; break; }
    Check(ok32, "FastUtils.CountDigits(uint) matches ToString().Length");
    Check(FastUtils.CountDigits(uint.MaxValue) == 10, "FastUtils.CountDigits(uint.MaxValue) == 10");

    ulong[] samples64 = { 0, 9, 10, 9_999_999, 10_000_000, 99_999_999_999_999, 100_000_000_000_000,
        9_999_999_999_999_999_999UL, ulong.MaxValue };
    bool ok64 = true;
    foreach (ulong value in samples64)
        if (FastUtils.CountDigits(value) != value.ToString().Length) { ok64 = false; break; }
    Check(ok64, "FastUtils.CountDigits(ulong) matches ToString().Length");

    // Signed overloads count the magnitude only (sign excluded), and MinValue must not overflow.
    Check(FastUtils.CountDigits(-5) == 1 && FastUtils.CountDigits(int.MinValue) == 10,
        "FastUtils.CountDigits(int) magnitude-only + MinValue");
    Check(FastUtils.CountDigits(-7L) == 1 && FastUtils.CountDigits(long.MinValue) == 19,
        "FastUtils.CountDigits(long) magnitude-only + MinValue");

    // Integer Log10 == digit count - 1, exact at powers of ten.
    Check(FastUtils.Log10(0u) == 0 && FastUtils.Log10(999u) == 2 && FastUtils.Log10(1000u) == 3
        && FastUtils.Log10(ulong.MaxValue) == 19, "FastUtils.Log10 exact at powers of ten");
}

// FastUtils alignment helpers + SpanBits (#196) — AlignUp/AlignDown/IsAligned over int/long/nuint and the
// non-owning span bit-packing helpers (Get/Set/Clear/Flip/PopCount/NextSetBit). Forces the
// BitOperations.IsPow2 validation and the POPCNT/TZCNT bit paths to compile under Native AOT.
{
    bool alignOk = FastUtils.AlignUp(7, 8) == 8 && FastUtils.AlignDown(7, 8) == 0 && FastUtils.IsAligned(16, 8)
        && FastUtils.AlignUp(5_000_000_001L, 4096L) == 5_000_003_584L
        && FastUtils.AlignUp((nuint)13, (nuint)16) == (nuint)16 && FastUtils.IsAligned((nuint)64, (nuint)64);
    Check(alignOk, "FastUtils alignment helpers (int/long/nuint)");

    bool alignThrows = false;
    try { FastUtils.AlignUp(0, 6); } catch (ArgumentOutOfRangeException) { alignThrows = true; }
    Check(alignThrows, "FastUtils.AlignUp rejects non-power-of-two alignment");

    Span<ulong> bits = stackalloc ulong[SpanBits.WordCount(192)];
    SpanBits.Set(bits, 5);
    SpanBits.Set(bits, 64);
    SpanBits.Set(bits, 130);
    bool spanOk = SpanBits.Get(bits, 5) && SpanBits.Get(bits, 64) && !SpanBits.Get(bits, 6)
        && SpanBits.PopCount(bits) == 3
        && SpanBits.NextSetBit(bits, 0) == 5 && SpanBits.NextSetBit(bits, 6) == 64
        && SpanBits.NextSetBit(bits, 131) == -1;
    SpanBits.Clear(bits, 64);
    spanOk &= !SpanBits.Get(bits, 64) && SpanBits.Flip(bits, 64) && SpanBits.PopCount(bits) == 3;
    Check(spanOk, "SpanBits get/set/clear/flip/popcount/scan");
}

// SimdReductions (#197) — fused single-pass MinMax (int/long/uint/ulong) and the overflow-checked, int-widening
// CheckedSum. Forces the Vector<T> Min/Max fold, the Vector.Widen accumulation, and the checked narrowing to
// compile under Native AOT.
{
    var data = new int[40];
    for (int i = 0; i < data.Length; i++) data[i] = i - 20; // -20..19
    data[0] = int.MinValue;
    data[^1] = int.MaxValue;
    var (min, max) = SimdReductions.MinMax(data);
    Check(min == int.MinValue && max == int.MaxValue, "SimdReductions.MinMax(int) extrema");

    var (lmin, lmax) = SimdReductions.MinMax(new[] { 5L, long.MinValue, 100L, long.MaxValue });
    Check(lmin == long.MinValue && lmax == long.MaxValue, "SimdReductions.MinMax(long) extrema");

    var (umin, umax) = SimdReductions.MinMax(new[] { 5u, 0u, uint.MaxValue, 7u });
    Check(umin == 0u && umax == uint.MaxValue, "SimdReductions.MinMax(uint) extrema");

    var sumData = new int[33];
    for (int i = 0; i < sumData.Length; i++) sumData[i] = i + 1; // 1..33 => 561
    Check(SimdReductions.CheckedSum(sumData) == 561, "SimdReductions.CheckedSum matches arithmetic");

    bool sumThrows = false;
    try { _ = SimdReductions.CheckedSum(new[] { int.MaxValue, int.MaxValue }); }
    catch (OverflowException) { sumThrows = true; }
    Check(sumThrows, "SimdReductions.CheckedSum throws on overflow");
}

// Branchless (#198) — guaranteed branch-free conditional select. Forces the mask-trick scalar overloads
// (int/long/float/double) and the bulk per-element span blend to compile under Native AOT.
{
    Check(Branchless.Select(true, 7, -3) == 7 && Branchless.Select(false, 7, -3) == -3, "Branchless.Select(int) both polarities");
    Check(Branchless.Select(true, long.MinValue, long.MaxValue) == long.MinValue, "Branchless.Select(long)");
    Check(Branchless.Select(false, 3.5f, -2.25f) == -2.25f, "Branchless.Select(float)");
    Check(Branchless.Select(true, double.NegativeInfinity, 1d) == double.NegativeInfinity, "Branchless.Select(double)");

    var cond = new[] { true, false, true, false };
    var t = new[] { 1, 2, 3, 4 };
    var f = new[] { 10, 20, 30, 40 };
    var dst = new int[4];
    Branchless.Select(cond, t, f, dst);
    Check(dst[0] == 1 && dst[1] == 20 && dst[2] == 3 && dst[3] == 40, "Branchless.Select span blend");

    bool blendThrows = false;
    try { Branchless.Select(new[] { true, false }, new[] { 1, 2, 3 }, new[] { 4, 5, 6 }, new int[3]); }
    catch (ArgumentException) { blendThrows = true; }
    Check(blendThrows, "Branchless.Select throws on length mismatch");
}

// SortedSpan (#313) — set algebra over already-sorted spans. Forces the generic merge, the galloping
// path taken when one side is 32x the other, and the destination-too-short throw to compile under
// Native AOT; the generic is constrained to IComparisonOperators<T, T, bool>, so this also pins that
// ILC can specialize a generic-math constraint per value type without a JIT to fall back on.
{
    ReadOnlySpan<int> a = [1, 3, 3, 5, 7, 9];
    ReadOnlySpan<int> b = [3, 5, 6, 9, 11];
    Span<int> destination = stackalloc int[16];

    int written = SortedSpan.Intersect(a, b, destination);
    Check(written == 3 && destination[0] == 3 && destination[1] == 5 && destination[2] == 9,
        "SortedSpan.Intersect collapses duplicates");

    written = SortedSpan.Union(a, b, destination);
    Check(written == 7 && destination[0] == 1 && destination[6] == 11, "SortedSpan.Union");

    written = SortedSpan.Except(a, b, destination);
    Check(written == 2 && destination[0] == 1 && destination[1] == 7, "SortedSpan.Except");

    Check(SortedSpan.IntersectCount(a, b) == 3 && SortedSpan.Overlaps(a, b), "SortedSpan.IntersectCount / Overlaps");

    // A long side forces the galloping path rather than the linear merge.
    var longRun = new int[1000];
    for (int i = 0; i < longRun.Length; i++) longRun[i] = i * 2;
    ReadOnlySpan<int> probes = [3, 500, 4000];
    written = SortedSpan.Intersect(probes, longRun, destination);
    Check(written == 1 && destination[0] == 500, "SortedSpan.Intersect galloping path");
    Check(SortedSpan.Except(probes, (ReadOnlySpan<int>)longRun, destination) == 2, "SortedSpan.Except galloping path");

    bool destinationThrows = false;
    try { _ = SortedSpan.Intersect(a, b, Span<int>.Empty); } catch (ArgumentException) { destinationThrows = true; }
    Check(destinationThrows, "SortedSpan throws on a destination that is too short");
}

// ValueListBuilder (#684) — the stack-then-pooled list builder. Forces the ref struct's scratch path,
// the ArrayPool growth path for both an unmanaged and a reference element type (the latter takes the
// IsReferenceOrContainsReferences clearing arms, folded per instantiation by ILC), and Dispose.
{
    var ints = new ValueListBuilder<int>(stackalloc int[4]);
    for (int i = 0; i < 100; i++) ints.Add(i);
    ints.Insert(0, -1);
    ints.RemoveAt(1);
    Check(ints.Count == 100 && ints[0] == -1 && ints[99] == 99, "ValueListBuilder<int> grows past its scratch");
    ints.AsSpan().Sort();
    Check(ints.ToArray()[0] == -1 && ints.TryPop(out int last) && last == 99, "ValueListBuilder<int> AsSpan / ToArray / TryPop");
    ints.Dispose();
    Check(ints.Count == 0 && ints.Capacity == 0, "ValueListBuilder<int>.Dispose resets the builder");

    var strings = new ValueListBuilder<string>(2);
    strings.AddRange(["a", "b", "c"]);
    strings.AddRange(strings.AsSpan());
    Check(strings.Count == 6 && strings[5] == "c", "ValueListBuilder<string> self AddRange");
    strings.Clear();
    Check(strings.Count == 0, "ValueListBuilder<string>.Clear");
    strings.Dispose();
}

// StreamVByte (#692) — the SIMD bulk integer codec. Forces the Vector128.ShuffleNative decode loops (plain
// and delta, whose prefix sum uses constant-index shuffles), the scalar loop that decodes whatever those
// loops leave, the static shuffle-mask tables, and the truncated-source throw to compile under Native AOT.
{
    var values = new uint[103];
    for (int i = 0; i < values.Length; i++) values[i] = (uint)(i * i * 7919);
    var buffer = new byte[StreamVByte.GetMaxEncodedLength(values.Length)];
    var decoded = new uint[values.Length];

    int written = StreamVByte.Encode(values, buffer);
    Check(StreamVByte.Decode(buffer, decoded) == written && decoded.AsSpan().SequenceEqual(values),
        "StreamVByte.Encode / Decode round trip");
    Check(StreamVByte.GetStreamLength(buffer, values.Length) == written, "StreamVByte.GetStreamLength");

    written = StreamVByte.EncodeDelta(values, buffer, initial: 5);
    Array.Clear(decoded);
    Check(StreamVByte.DecodeDelta(buffer.AsSpan(0, written), decoded, initial: 5) == written
        && decoded.AsSpan().SequenceEqual(values), "StreamVByte.EncodeDelta / DecodeDelta round trip");

    bool truncatedThrows = false;
    try { _ = StreamVByte.Decode(buffer.AsSpan(0, written - 1), decoded); } catch (ArgumentException) { truncatedThrows = true; }
    Check(truncatedThrows, "StreamVByte throws on a truncated source");
}

// EditDistance (#765) — bit-parallel Levenshtein. Compiles the generic kernels over char and byte, on both sides
// of the 64-element strip, with and without a limit.
{
    string longer = new string('x', 100) + "kitten" + new string('y', 100);
    string other = "a" + new string('x', 100) + "sitting" + new string('y', 99) + "z";
    byte[] longerBytes = System.Text.Encoding.ASCII.GetBytes(longer);
    byte[] otherBytes = System.Text.Encoding.ASCII.GetBytes(other);

    Check(EditDistance.Levenshtein("kitten", "sitting") == 3, "EditDistance.Levenshtein over chars");
    Check(EditDistance.Levenshtein("kitten"u8, "sitting"u8) == 3, "EditDistance.Levenshtein over bytes");
    Check(EditDistance.Levenshtein(longer, other) == 5, "EditDistance.Levenshtein over several strips");
    Check(EditDistance.TryLevenshtein(longerBytes, otherBytes, 5, out int within) && within == 5,
        "EditDistance.TryLevenshtein within the limit");
    Check(!EditDistance.TryLevenshtein(longer, other, 4, out int past) && past == -1,
        "EditDistance.TryLevenshtein past the limit");
}

// IHashProvider64 (#304) — the 64-bit hasher surface and the sketch dispatch that selects it.
// The dispatch is a JIT/ILC-folded type test plus a once-boxed interface reference held in a
// static generic field, so this forces ILC to compile both the folded constant and the boxed
// interface call for a value-type hasher — the shapes most likely to differ from the JIT.
{
    Check(new Int64WangHasher().Hash64(42L) != 0UL, "Int64WangHasher.Hash64");
    Check((int)new Int64Murmur3Hasher().Hash64(42L) == new Int64Murmur3Hasher().Hash(42L),
        "Int64Murmur3Hasher.Hash64 low half == Hash");
    Check((int)new UInt64Murmur3Hasher().Hash64(42UL) == new UInt64Murmur3Hasher().Hash(42UL),
        "UInt64Murmur3Hasher.Hash64 low half == Hash");
    Check((int)new UInt64WangHasher().Hash64(42UL) == new UInt64WangHasher().Hash(42UL),
        "UInt64WangHasher.Hash64 low half == Hash");
    Guid probeGuid = new Guid("12345678-1234-1234-1234-1234567890AB");
    Check((int)new GuidHasher().Hash64(probeGuid) == new GuidHasher().Hash(probeGuid),
        "GuidHasher.Hash64 low half == Hash");

    ulong s64 = new StringXxHash64Hasher().Hash64("celerity");
    Check(unchecked((int)(s64 ^ (s64 >> 32))) == new StringXxHash64Hasher().Hash("celerity"),
        "StringXxHash64Hasher.Hash64 xor-fold == Hash");

    // The sketches must take the 64-bit path and stay accurate on it.
    var hll64 = new HyperLogLog<long, Int64WangHasher>();
    for (long i = 0; i < 20_000; i++) hll64.Add(i);
    long est = hll64.EstimateCardinality();
    Check(est > 18_000 && est < 22_000, "HyperLogLog with a 64-bit hasher");

    var bloom64 = new BloomFilter<long, Int64Murmur3Hasher>(2_000, 0.01);
    for (long i = 0; i < 2_000; i++) bloom64.Add(i);
    bool bloomOk = true;
    for (long i = 0; i < 2_000; i++) bloomOk &= bloom64.Contains(i);
    Check(bloomOk, "BloomFilter with a 64-bit hasher: no false negatives");

    var cms64 = new CountMinSketch<string, StringXxHash64Hasher>(0.001, 0.01);
    cms64.Add("celerity", 5);
    cms64.Add(null!); // null must still bypass the hasher on the 64-bit path
    Check(cms64.EstimateCount("celerity") >= 5 && cms64.EstimateCount(null!) >= 1,
        "CountMinSketch with a 64-bit string hasher + null element");

    var xor64 = new XorFilter<long, Int64WangHasher>(new long[] { 1, 2, 3 });
    Check(xor64.Contains(1) && xor64.Contains(2) && xor64.Contains(3),
        "XorFilter with a 64-bit hasher");

    // HashQualityEvaluator's 64-bit surface.
    var report64 = HashQualityEvaluator.Evaluate64<long, Int64WangHasher>(new long[] { 1, 2, 3, 4 }, 8);
    Check(report64.KeyCount == 4 && report64.DistinctHashCount == 4, "HashQualityEvaluator.Evaluate64");
}

// IDictionary<,> — the mutable BCL interface on the dictionary family. Worth pinning under ILC
// specifically: Keys / Values are readonly structs reached through ICollection<T>, so the interface
// path boxes them and dispatches through an unboxing stub the AOT compiler has to generate. A plain
// foreach over the concrete type never exercises that.
{
    void DriveInterface(IDictionary<int, string?> map, string label)
    {
        map.Add(0, "zero");                                        // out-of-band default-key slot
        map.Add(new KeyValuePair<int, string?>(1, "one"));
        map[2] = "two";

        Check(map.Count == 3 && !map.IsReadOnly, $"{label} as IDictionary: count / IsReadOnly");
        Check(map.Contains(new KeyValuePair<int, string?>(1, "one")), $"{label} as IDictionary: Contains(pair)");
        Check(!map.Contains(new KeyValuePair<int, string?>(1, "uno")), $"{label} as IDictionary: pair mismatch");

        ICollection<int> keys = map.Keys;
        ICollection<string?> values = map.Values;
        Check(keys.Count == 3 && keys.Contains(0), $"{label} as IDictionary: boxed key view");
        Check(values.Count == 3 && values.Contains("two"), $"{label} as IDictionary: boxed value view");

        var keyBuffer = new int[3];
        keys.CopyTo(keyBuffer, 0);
        Check(keyBuffer[0] + keyBuffer[1] + keyBuffer[2] == 3, $"{label} as IDictionary: key view CopyTo");

        try
        {
            keys.Add(9);
            Check(false, $"{label} as IDictionary: key view is read-only");
        }
        catch (NotSupportedException)
        {
            Check(true, $"{label} as IDictionary: key view is read-only");
        }

        var pairs = new KeyValuePair<int, string?>[3];
        map.CopyTo(pairs, 0);
        Check(pairs.Length == 3, $"{label} as IDictionary: CopyTo");

        Check(!map.Remove(new KeyValuePair<int, string?>(2, "stale")), $"{label} as IDictionary: stale pair kept");
        Check(map.Remove(new KeyValuePair<int, string?>(2, "two")), $"{label} as IDictionary: Remove(pair)");
        Check(map.Remove(0) && !map.ContainsKey(0), $"{label} as IDictionary: Remove(key)");

        map.Clear();
        Check(map.Count == 0, $"{label} as IDictionary: Clear");
    }

    DriveInterface(new CelerityDictionary<int, string, Int32WangNaiveHasher>(), "CelerityDictionary");
    DriveInterface(new SwissDictionary<int, string, Int32WangNaiveHasher>(), "SwissDictionary");
    DriveInterface(new RobinHoodDictionary<int, string, Int32WangNaiveHasher>(), "RobinHoodDictionary");
    DriveInterface(new HashCachingDictionary<int, string, Int32WangNaiveHasher>(), "HashCachingDictionary");
    DriveInterface(new SmallDictionary<int, string>(), "SmallDictionary");
    DriveInterface(new IntDictionary<string>(), "IntDictionary");

    using (var pooled = new PooledCelerityDictionary<int, string, Int32WangNaiveHasher>())
        DriveInterface(pooled, "PooledCelerityDictionary");

    // The two key shapes the helper cannot take: a long key and an enum key.
    IDictionary<long, string?> longMap = new LongDictionary<string>();
    longMap.Add(1L << 40, "high");
    Check(longMap.Keys.Contains(1L << 40) && longMap.Values.Contains("high"),
        "LongDictionary as IDictionary: boxed views");

    IDictionary<DayOfWeek, string?> enumMap = new EnumMap<DayOfWeek, string>();
    enumMap.Add(DayOfWeek.Monday, "mon");
    Check(enumMap.Keys.Contains(DayOfWeek.Monday) && !enumMap.ContainsKey(DayOfWeek.Sunday),
        "EnumMap as IDictionary: boxed key view");
}

// Celerity.Sorting — RadixSort / CountingSort / PartialSort (#309) / StringSort (#596) / KWayMerge / StableSort.
//
// Every shape that forces a distinct native instantiation: both radix widths, both signed and
// IEEE-754 key transforms, the key+payload generic over a reference payload (which is where the
// pooled scratch has to be cleared on return), the argsort, the bounded-range counting sort, and
// both PartialSort comparer forms — the IComparable<T> default and a caller-supplied struct
// comparer, which is a second closed generic over the same selection code.
{
    int[] signed = [3, -1, int.MinValue, 0, int.MaxValue, -7, 2];
    RadixSort.Sort(signed.AsSpan());
    Check(signed[0] == int.MinValue && signed[^1] == int.MaxValue, "RadixSort int order");

    uint[] unsigned = [7, 0, uint.MaxValue, 3];
    RadixSort.SortWithScratch(unsigned.AsSpan(), new uint[4].AsSpan());
    Check(unsigned[0] == 0 && unsigned[^1] == uint.MaxValue, "RadixSort uint order with scratch");

    long[] wide = [1L << 40, -1L << 40, 0L];
    RadixSort.Sort(wide.AsSpan());
    Check(wide[0] == -(1L << 40) && wide[^1] == 1L << 40, "RadixSort long order");

    ulong[] wideUnsigned = [ulong.MaxValue, 0UL, 1UL << 40];
    RadixSort.SortWithScratch(wideUnsigned.AsSpan(), new ulong[3].AsSpan());
    Check(wideUnsigned[0] == 0UL && wideUnsigned[^1] == ulong.MaxValue, "RadixSort ulong order with scratch");

    float[] singles = [1.5f, -2.5f, 0f, float.PositiveInfinity, float.NegativeInfinity];
    RadixSort.Sort(singles.AsSpan());
    Check(float.IsNegativeInfinity(singles[0]) && float.IsPositiveInfinity(singles[^1]), "RadixSort float order");

    double[] doubles = [1.5, -2.5, 0d, double.PositiveInfinity, double.NegativeInfinity];
    RadixSort.Sort(doubles.AsSpan());
    Check(double.IsNegativeInfinity(doubles[0]) && double.IsPositiveInfinity(doubles[^1]), "RadixSort double order");

    // Reference-typed payload: the pooled value scratch is cleared on return for this instantiation.
    int[] payloadKeys = [3, 1, 2];
    string[] payload = ["three", "one", "two"];
    RadixSort.Sort<string>(payloadKeys.AsSpan(), payload.AsSpan());
    Check(payload[0] == "one" && payload[^1] == "three", "RadixSort key+payload");

    int[] pairKeys = [5, 4, 6];
    int[] pairValues = [50, 40, 60];
    RadixSort.SortWithScratch(pairKeys.AsSpan(), pairValues.AsSpan(), new int[3].AsSpan(), new int[3].AsSpan());
    Check(pairValues[0] == 40 && pairValues[^1] == 60, "RadixSort key+payload with scratch");

    int[] rankKeys = [30, 10, 20];
    int[] ranks = new int[3];
    RadixSort.ArgSort(rankKeys, ranks.AsSpan());
    Check(ranks[0] == 1 && ranks[^1] == 0 && rankKeys[0] == 30, "RadixSort.ArgSort ranks without reordering");

    byte[] bytes = [5, 255, 0, 5, 1];
    CountingSort.Sort(bytes.AsSpan());
    Check(bytes[0] == 0 && bytes[^1] == 255, "CountingSort byte order");

    ushort[] shorts = [40_000, 0, 65_535, 7];
    CountingSort.Sort(shorts.AsSpan());
    Check(shorts[0] == 0 && shorts[^1] == 65_535, "CountingSort ushort order");

    int[] ranged = [3, -2, 0, 3, -5];
    string[] rangedPayload = ["a", "b", "c", "d", "e"];
    CountingSort.Sort<string>(ranged.AsSpan(), rangedPayload.AsSpan(), -5, 3);
    Check(ranged[0] == -5 && rangedPayload[0] == "e", "CountingSort range key+payload");

    int[] scratchRanged = [2, 1, 0];
    CountingSort.SortWithScratch(scratchRanged.AsSpan(), 0, 2, new int[CountingSort.RequiredCounts(0, 2)].AsSpan());
    Check(scratchRanged[0] == 0 && scratchRanged[^1] == 2, "CountingSort range with counter buffer");

    int[] selection = [9, 1, 8, 2, 7, 3, 6, 4, 5, 0];
    PartialSort.Sort(selection.AsSpan(), 3);
    Check(selection[0] == 0 && selection[1] == 1 && selection[2] == 2, "PartialSort.Sort smallest prefix");

    PartialSort.Select(selection.AsSpan(), 5, default(DescendingIntComparer));
    Array.Sort(selection, 0, 5);
    Check(selection[0] == 5 && selection[4] == 9, "PartialSort.Select with a struct comparer");

    int[] top = new int[3];
    Check(PartialSort.TopK<int>(selection, top.AsSpan()) == 3 && top[0] == 9 && top[^1] == 7, "PartialSort.TopK");

    // StringSort: the keys-only sort on the stack buffer and on the pooled one (above 256 keys), the
    // key+payload generic over a value-typed payload, and the argsort.
    string[] words = ["pear", "Apple", "apple", "", "pea", "pear\0"];
    StringSort.Sort(words.AsSpan());
    Check(words[0] == "" && words[1] == "Apple" && words[^1] == "pear\0", "StringSort ordinal order");

    string[] many = new string[1_000];
    for (int i = 0; i < many.Length; i++)
        many[i] = "key:" + ((i * 7_919) % many.Length).ToString("D4");
    StringSort.Sort(many.AsSpan());
    Check(many[0] == "key:0000" && many[^1] == "key:0999", "StringSort pooled working state");

    string[] wordKeys = ["b", "a", "b"];
    int[] wordValues = [0, 1, 2];
    StringSort.Sort(wordKeys.AsSpan(), wordValues.AsSpan());
    Check(wordValues[0] == 1 && wordValues[1] == 0 && wordValues[2] == 2, "StringSort stable key+payload");

    int[] wordRanks = new int[3];
    StringSort.ArgSort(["z", "x", "y"], wordRanks.AsSpan());
    Check(wordRanks[0] == 1 && wordRanks[1] == 2 && wordRanks[2] == 0, "StringSort.ArgSort");

    // KWayMerge: the span merge through the tree (three runs) over a value type and over a reference
    // type, whose pooled key buffer is cleared on return, and the lazy merge, an iterator state
    // machine closed over a struct comparer.
    int[] merged = new int[7];
    KWayMerge.Merge<int>([1, 4, 7, 2, 5, 3, 6], [3, 2, 2], merged);
    Check(merged.AsSpan().SequenceEqual([1, 2, 3, 4, 5, 6, 7]), "KWayMerge.Merge int runs");

    string[] mergedWords = new string[4];
    KWayMerge.Merge<string>(["ant", "fox", "bee", "cat"], [2, 1, 1], mergedWords);
    Check(mergedWords[0] == "ant" && mergedWords[^1] == "fox", "KWayMerge.Merge string runs");

    int[] lazy = KWayMerge.Merge(new[] { new[] { 9, 1 }, new[] { 8 }, new[] { 7, 0 } }, default(DescendingIntComparer)).ToArray();
    Check(lazy.AsSpan().SequenceEqual([9, 8, 7, 1, 0]), "KWayMerge.Merge lazy with a struct comparer");

    // StableSort: the natural-order keys-only sort past the 16-element run (so a merge buffer is rented),
    // the key+payload form over a reference payload, whose pooled buffer is cleared on return, and a
    // struct comparer, which is a second closed generic over the same merge code.
    int[] stableKeys = Enumerable.Range(0, 40).Select(i => (i * 7) % 5).ToArray();
    string[] stableTags = Enumerable.Range(0, 40).Select(i => i.ToString()).ToArray();
    StableSort.Sort(stableKeys.AsSpan(), stableTags.AsSpan());
    Check(stableKeys[0] == 0 && stableKeys[^1] == 4 && stableTags[0] == "0" && stableTags[1] == "5", "StableSort stable key+payload");

    int[] stableDescending = Enumerable.Range(0, 40).ToArray();
    StableSort.Sort(stableDescending.AsSpan(), default(DescendingIntComparer));
    Check(stableDescending[0] == 39 && stableDescending[^1] == 0, "StableSort with a struct comparer");

    string[] stableWords = Enumerable.Range(0, 40).Select(i => "w" + (39 - i).ToString("D2")).ToArray();
    StableSort.Sort(stableWords.AsSpan());
    Check(stableWords[0] == "w00" && stableWords[^1] == "w39", "StableSort natural order over strings");
}

// Celerity.Statistics — DDSketch / ReservoirSampler / WeightedReservoirSampler / RunningStatistics (#377) / RunningCovariance / RollingQuantile /
// AliasTable / DynamicWeightedSampler / KllSketch.
//
// The shapes that force distinct native instantiations: the sketch's two ladders and its zero
// counter, the sampler over both a value-typed and a reference-typed element (and over a second
// generator, so the struct-PRNG generic is closed twice), the weighted sampler over the same two shapes and
// generators, with its span overload and its merge, the moment accumulator, which is a
// mutable struct whose ref-accumulation path is the one a caller is meant to use, its two-variable
// sibling, whose span overload runs on Vector<double>, and the rolling
// quantile over a value type and a reference type, whose heap entries are a generic struct, the alias
// table's constrained-generic draw closed over two generators, and the KLL sketch over both, whose sorted
// view pairs a generic key array with a weight array in one Array.Sort.
{
    var sketch = new DDSketch(0.01d, 1024);
    for (int i = 1; i <= 1_000; i++)
    {
        sketch.Add(i);
        sketch.Add(-i);
    }

    sketch.Add(0d, 5L);
    Check(sketch.Count == 2_005 && sketch.Min == -1_000d && sketch.Max == 1_000d, "DDSketch exact tiers");
    Check(Math.Abs(sketch.GetQuantile(0.5d)) <= 1d, "DDSketch median of a symmetric stream");
    Check(sketch.GetQuantile(0.99d) > 900d, "DDSketch upper quantile");

    Span<double> quantiles = stackalloc double[2];
    sketch.GetQuantiles([0.9d, 0.99d], quantiles);
    Check(quantiles[1] >= quantiles[0], "DDSketch batched quantiles");

    var shard = new DDSketch(0.01d, 1024);
    shard.Add(5_000d);
    sketch.Merge(shard);
    Check(sketch.Max == 5_000d && !sketch.HasCollapsed, "DDSketch merge");

    var numbers = new ReservoirSampler<int>(capacity: 8, seed: 42UL);
    for (int i = 0; i < 5_000; i++)
    {
        numbers.Add(i);
    }

    Check(numbers.Count == 8 && numbers.TotalSeen == 5_000 && numbers.IsFull, "ReservoirSampler over a value type");

    var words = new ReservoirSampler<string, Xoshiro256StarStar>(3, new Xoshiro256StarStar(7UL));
    words.Add(["alpha", "beta", "gamma", "delta"]);
    Check(words.Count == 3 && words[0] is not null, "ReservoirSampler over a reference type and a second generator");

    var weightedNumbers = new WeightedReservoirSampler<int>(capacity: 8, seed: 42UL);
    weightedNumbers.Add(-1, 0d);
    for (int i = 0; i < 5_000; i++)
    {
        weightedNumbers.Add(i, 1d + (i % 7));
    }

    Check(weightedNumbers.Count == 8 && weightedNumbers.TotalSeen == 5_001 && weightedNumbers.IsFull, "WeightedReservoirSampler over a value type");
    Check(weightedNumbers.TotalWeight == 19_995d && !weightedNumbers.Sample.Contains(-1), "WeightedReservoirSampler never retains a zero weight");

    var weightedWords = new WeightedReservoirSampler<string, Xoshiro256StarStar>(3, new Xoshiro256StarStar(7UL));
    weightedWords.Add(["alpha", "beta", "gamma", "delta"], [1d, 2d, 0d, 3d]);
    Check(
        weightedWords.Count == 3 && weightedWords.Contains("alpha") && weightedWords.Contains("beta") && weightedWords.Contains("delta"),
        "WeightedReservoirSampler over a reference type and a second generator");

    var weightedShard = new WeightedReservoirSampler<string, Xoshiro256StarStar>(3, new Xoshiro256StarStar(11UL));
    weightedShard.Add(["epsilon", "zeta"], [5d, 5d]);
    weightedWords.Merge(weightedShard);
    Check(
        weightedWords.Count == 3 && weightedWords.TotalSeen == 6 && weightedWords.TotalWeight == 16d && !weightedWords.Contains("gamma"),
        "WeightedReservoirSampler merge");

    RunningStatistics[] perBucket = new RunningStatistics[2];
    perBucket[1].Add([2d, 4d, 4d, 4d, 5d, 5d, 7d, 9d]);
    Check(perBucket[1].Count == 8 && Math.Abs(perBucket[1].Mean - 5d) < 1e-9, "RunningStatistics accumulated through a ref");
    Check(Math.Abs(perBucket[1].PopulationStandardDeviation - 2d) < 1e-9, "RunningStatistics population deviation");

    RunningStatistics combined = RunningStatistics.Combine(perBucket[1], new RunningStatistics([1d, 9d]));
    Check(combined.Count == 10 && combined.Min == 1d && combined.Max == 9d, "RunningStatistics merge");

    // The span overload runs the Vector<double> block path; the per-pair adds run the scalar
    // recurrence through an array element, the ref a caller is meant to use.
    double[] payload = new double[300];
    double[] latency = new double[300];
    for (int i = 0; i < payload.Length; i++)
    {
        payload[i] = i;
        latency[i] = (2.5d * i) + 40d;
    }

    RunningCovariance[] fits = new RunningCovariance[2];
    fits[0].Add(payload, latency);
    fits[1].Add(1_000d, 2_540d);
    fits[1].Add(1_001d, 2_542.5d);
    Check(Math.Abs(fits[0].Slope - 2.5d) < 1e-9 && Math.Abs(fits[0].Intercept - 40d) < 1e-6, "RunningCovariance span fit");
    Check(Math.Abs(fits[0].Correlation - 1d) < 1e-12, "RunningCovariance correlation");
    RunningCovariance mergedFit = RunningCovariance.Combine(fits[0], fits[1]);
    Check(mergedFit.Count == 302 && Math.Abs(mergedFit.Slope - 2.5d) < 1e-9, "RunningCovariance merge");

    var median = new RollingQuantile<double>(windowSize: 5, quantile: 0.5d);
    median.Add([9d, 1d, 7d, 3d, 5d]);
    Check(median.IsFull && median.Value == 5d, "RollingQuantile median of a full window");
    median.Add([100d, 200d]);
    Check(median.Value == 7d && median.Count == 5, "RollingQuantile evicts the oldest values");

    var lowest = new RollingQuantile<string>(windowSize: 2, quantile: 0d);
    lowest.Add(["pear", "apple", "fig"]);
    Check(lowest.TryGetValue(out string? first) && first == "apple", "RollingQuantile over a reference type");

    var weighted = new AliasTable([0d, 3d, 1d]);
    var aliasRng = new Pcg32(5UL);
    int[] draws = new int[2_000];
    weighted.Sample(ref aliasRng, draws);
    int ones = draws.Count(d => d == 1);
    Check(weighted.Count == 3 && !draws.Contains(0) && ones > 1_300 && ones < 1_700, "AliasTable bulk draws follow the weights");
    var otherRng = new Xoshiro256StarStar(9UL);
    Check(weighted.Sample(ref otherRng) is 1 or 2, "AliasTable over a second generator");

    var moving = new DynamicWeightedSampler([0d, 3d, 1d]);
    var movingRng = new Pcg32(5UL);
    int[] movingDraws = new int[2_000];
    moving.Sample(ref movingRng, movingDraws);
    int movingOnes = movingDraws.Count(d => d == 1);
    Check(!movingDraws.Contains(0) && movingOnes > 1_300 && movingOnes < 1_700, "DynamicWeightedSampler bulk draws follow the weights");
    moving[1] = 0d;
    moving[0] = 2d;
    var movingOther = new Xoshiro256StarStar(9UL);
    Check(moving.TotalWeight == 3d && moving.Sample(ref movingOther) is 0 or 2 && moving.Select(2.5d) == 2, "DynamicWeightedSampler after updates, over a second generator");

    var kll = new KllSketch<double>(k: KllSketch<double>.MinK, seed: 7UL);
    for (int i = 1; i <= 1_000; i++)
    {
        kll.Add(i);
    }

    Check(kll.Count == 1_000 && kll.RetainedCount < 1_000, "KllSketch compacts");
    Check(kll.GetQuantile(0d) == 1d && kll.GetQuantile(1d) == 1_000d, "KllSketch exact extremes");
    double kllMedian = kll.GetQuantile(0.5d);
    Check(kllMedian > 250d && kllMedian < 750d, "KllSketch median");

    var fruit = new KllSketch<string>();
    fruit.Add(["pear", "apple", "fig"]);
    var moreFruit = new KllSketch<string>();
    moreFruit.Add("kiwi");
    fruit.Merge(moreFruit);
    Check(fruit.Count == 4 && fruit.Min == "apple" && fruit.GetRank("fig") == 0.5d, "KllSketch over a reference type, merged");
}

// Celerity.Ring — ConsistentHashRing / RendezvousHash / MaglevHash / AnchorHash.
//
// The first of the three showcase-tier packages. They set IsAotCompatible like the rest of the family,
// so the analyzers already covered them, but until they were referenced here no native binary closed
// their generics. What is ILC-specific is the arity: a ring is closed over a node payload, a key type
// *and* a struct key hasher, and it holds a second hasher (StringXxHash3Hasher) for the node identities,
// so each ring a caller declares is a specialization carrying two devirtualized Hash calls plus the
// layout of a private generic nested snapshot class. Exercise both ring shapes, the weighted placement,
// the replica walk, the removal that only remaps the departing node's keys, and the String* subclasses.
{
    var ring = new ConsistentHashRing<int, string, StringXxHash3Hasher>(virtualNodesPerNode: 64);
    ring.Add("a", 1);
    ring.Add("b", 2);
    ring.Add("c", 3, weight: 2); // twice the virtual nodes, so roughly twice the share
    Check(ring.NodeCount == 3 && ring.Contains("c") && !ring.Contains("z"), "ConsistentHashRing registry");
    Check(ring.VirtualNodesPerNode == 64 && ring.VirtualNodeCount == 64 * (1 + 1 + 2),
        "ConsistentHashRing weighted virtual-node count");

    int owner = ring.GetNode("user-42");
    Check(owner is 1 or 2 or 3, "ConsistentHashRing routes to a registered node");
    Check(ring.GetNode("user-42") == owner, "ConsistentHashRing routing is stable");
    Check(ring.TryGetNode("user-42", out int sameOwner) && sameOwner == owner, "ConsistentHashRing.TryGetNode");
    IReadOnlyList<int> replicas = ring.GetReplicas("user-42", 3);
    Check(replicas.Count == 3 && replicas[0] == owner, "ConsistentHashRing replica walk starts at the owner");
    Check(ring.GetReplicas("user-42", 9).Count == 3, "ConsistentHashRing replicas cap at the node count");
    Span<int> replicaBuffer = stackalloc int[4];
    Check(ring.GetReplicas("user-42", replicaBuffer) == 3 && replicaBuffer[0] == replicas[0]
        && replicaBuffer[1] == replicas[1] && replicaBuffer[2] == replicas[2],
        "ConsistentHashRing span replica walk matches the list");

    // The property the type exists for: removing a node moves only the keys it owned.
    var keys = new string[256];
    var before = new int[256];
    for (int i = 0; i < keys.Length; i++)
    {
        keys[i] = $"key-{i}";
        before[i] = ring.GetNode(keys[i]);
    }

    Check(ring.Remove("b") && !ring.Contains("b") && !ring.Remove("b"), "ConsistentHashRing.Remove");
    bool onlyRemovedMoved = true;
    for (int i = 0; i < keys.Length; i++)
        onlyRemovedMoved &= before[i] == 2 || ring.GetNode(keys[i]) == before[i];
    Check(onlyRemovedMoved, "ConsistentHashRing only remaps the removed node's keys");

    var empty = new ConsistentHashRing<int, string, StringXxHash3Hasher>();
    Check(!empty.TryGetNode("x", out _) && empty.GetReplicas("x", 2).Count == 0, "ConsistentHashRing empty ring");

    // Rendezvous (HRW): no ring array, a per-(node, key) score instead — the same shape closed over a
    // value-typed key, so the key hasher specializes to a different width.
    var hrw = new RendezvousHash<string, long, Int64WangHasher>();
    hrw.Add("alpha", "alpha-node");
    hrw.Add("beta", "beta-node", weight: 3);
    Check(hrw.NodeCount == 2 && hrw.Contains("beta"), "RendezvousHash registry");
    string hrwOwner = hrw.GetNode(99L);
    Check(hrwOwner is "alpha-node" or "beta-node", "RendezvousHash routes to a registered node");
    Check(hrw.GetNode(99L) == hrwOwner && hrw.TryGetNode(99L, out string hrwSame) && hrwSame == hrwOwner,
        "RendezvousHash routing is stable");
    IReadOnlyList<string> hrwReplicas = hrw.GetReplicas(99L, 2);
    Check(hrwReplicas.Count == 2 && hrwReplicas[0] == hrwOwner,
        "RendezvousHash replica order starts at the owner");
    var hrwBuffer = new string[3];
    Check(hrw.GetReplicas(99L, hrwBuffer) == 2 && hrwBuffer[0] == hrwReplicas[0] && hrwBuffer[1] == hrwReplicas[1]
        && hrwBuffer[2] is null, "RendezvousHash span ranking matches the list and leaves the tail untouched");
    Check(hrw.Remove("beta") && hrw.NodeCount == 1, "RendezvousHash.Remove");

    // The String* subclasses close the generic for the caller: two more instantiations, fixed by the package.
    var stringRing = new StringConsistentHashRing<int>(virtualNodesPerNode: 16);
    stringRing.Add("only", 7);
    Check(stringRing.GetNode("anything") == 7, "StringConsistentHashRing single node owns every key");

    var stringHrw = new StringRendezvousHash<int>();
    stringHrw.Add("only", 7);
    Check(stringHrw.GetNode("anything") == 7, "StringRendezvousHash single node owns every key");

    // Maglev: a prime-sized lookup table filled by node permutations, closed over a value-typed key and its
    // identity hasher, so a key's slot is its own value and the table can be read back slot by slot.
    var maglev = new MaglevHash<string, uint, UInt32IdentityHasher>(tableSize: 31);
    maglev.Add("a", "a");
    maglev.Add("b", "b", weight: 2);
    maglev.Add("c", "c");
    Check(maglev.NodeCount == 3 && maglev.TableSize == 31 && maglev.Contains("b"), "MaglevHash registry");
    int maglevA = 0, maglevB = 0, maglevC = 0;
    for (uint slot = 0; slot < 31; slot++)
    {
        switch (maglev.GetNode(slot))
        {
            case "a": maglevA++; break;
            case "b": maglevB++; break;
            case "c": maglevC++; break;
        }
    }

    // 31 slots over a total weight of 4 is 7 full rounds (28 slots) plus a partial one.
    Check(maglevA + maglevB + maglevC == 31 && maglevA is 7 or 8 && maglevC is 7 or 8 && maglevB is >= 14 and <= 16,
        "MaglevHash fills its table in weighted turns");
    IReadOnlyList<string> maglevReplicas = maglev.GetReplicas(5u, 3);
    var maglevBuffer = new string[4];
    Check(maglevReplicas.Count == 3 && maglevReplicas[0] == maglev.GetNode(5u)
        && maglev.GetReplicas(5u, maglevBuffer) == 3 && maglevBuffer[2] == maglevReplicas[2] && maglevBuffer[3] is null,
        "MaglevHash span replica walk matches the list");
    Check(maglev.Remove("b") && maglev.NodeCount == 2 && maglev.TryGetNode(5u, out string? maglevOwner)
        && maglevOwner is "a" or "c", "MaglevHash.Remove");

    var stringMaglev = new StringMaglevHash<int>(tableSize: 7);
    stringMaglev.Add("only", 7);
    Check(stringMaglev.GetNode("anything") == 7, "StringMaglevHash single node owns every key");

    // AnchorHash: a fixed-capacity anchor of buckets, closed over a value-typed key and its identity hasher. A
    // removal moves only the departing node's keys, and re-adding it restores every assignment.
    var anchor = new AnchorHash<string, uint, UInt32IdentityHasher>(capacity: 16);
    anchor.Add("a", "a");
    anchor.Add("b", "b", weight: 2);
    anchor.Add("c", "c");
    Check(anchor.NodeCount == 3 && anchor.Capacity == 16 && anchor.Contains("b"), "AnchorHash registry");
    var anchorBefore = new string[512];
    for (uint key = 0; key < 512; key++)
        anchorBefore[key] = anchor.GetNode(key);
    Check(anchor.Remove("b") && anchor.NodeCount == 2, "AnchorHash.Remove");
    bool anchorMinimal = true;
    for (uint key = 0; key < 512; key++)
    {
        string anchorOwner = anchor.GetNode(key);
        if (anchorOwner == "b" || (anchorBefore[key] != "b" && anchorOwner != anchorBefore[key]))
            anchorMinimal = false;
    }

    Check(anchorMinimal, "AnchorHash moves only the departing node's keys");
    anchor.Add("b", "b", weight: 2);
    bool anchorRestored = true;
    for (uint key = 0; key < 512; key++)
        anchorRestored &= anchor.GetNode(key) == anchorBefore[key];
    Check(anchorRestored, "AnchorHash re-add restores every assignment");
    IReadOnlyList<string> anchorReplicas = anchor.GetReplicas(5u, 3);
    var anchorBuffer = new string[4];
    Check(anchorReplicas.Count == 3 && anchorReplicas[0] == anchor.GetNode(5u)
        && anchor.GetReplicas(5u, anchorBuffer) == 3 && anchorBuffer[2] == anchorReplicas[2] && anchorBuffer[3] is null,
        "AnchorHash span replica walk matches the list");

    var stringAnchor = new StringAnchorHash<int>(capacity: 4);
    stringAnchor.Add("only", 7);
    Check(stringAnchor.GetNode("anything") == 7 && stringAnchor.TryGetNode("x", out int anchorOnly) && anchorOnly == 7,
        "StringAnchorHash single node owns every key");
}

// Celerity.Sentinel — AbuseTracker / StripedAbuseTracker.
//
// The package that fans one key into four sketches at once, so a single closed AbuseTracker roots
// CountMinSketch, TopKSketch, HyperLogLog and BloomFilter over the same key type and hasher — four
// instantiations behind one type the caller names, and the nullable first-seen filter means both arms of
// that field have to be compiled. Snapshot sorts an Offender<TKey>[] through a Comparison<T> delegate,
// the same shape TopKSketch.GetTopK uses. Exercise the observe path, the report, the disabled first-seen
// arm, the merge, and the lane fan-out over a value-typed key.
{
    var tracker = new AbuseTracker<string, StringXxHash3Hasher>(new AbuseTrackerOptions
    {
        OffenderCapacity = 16,
        DistinctPrecision = 12,
        ExpectedDistinctKeys = 10_000,
    });

    ObservationResult first = tracker.Observe("10.0.0.1");
    Check(tracker.TracksFirstSeen && first.IsFirstSeen && first.EstimatedCount >= 1,
        "AbuseTracker first observation");
    Check(!tracker.Observe("10.0.0.1").IsFirstSeen, "AbuseTracker second observation is not first-seen");

    for (int i = 0; i < 1_000; i++)
    {
        tracker.Observe("10.0.0.1");   // the abuser
        tracker.Observe($"visitor-{i}"); // the rotating long tail a bounded tracker has to survive
    }

    Check(tracker.EstimateCount("10.0.0.1") >= 1_002, "AbuseTracker never underestimates the abuser");
    Check(tracker.HasProbablySeen("10.0.0.1") && !tracker.HasProbablySeen("never-observed-key"),
        "AbuseTracker first-seen filter");
    Check(tracker.EstimateDistinctKeys() > 500, "AbuseTracker distinct-key estimate");
    Check(tracker.TotalObservations == 2 + 2_000, "AbuseTracker total observations");

    AbuseReport<string> report = tracker.Snapshot(5);
    Check(report.Offenders.Count == 5, "AbuseTracker report size");
    Check(report.Offenders[0].Key == "10.0.0.1" && report.Offenders[0].EstimatedCount >= 1_002,
        "AbuseTracker report ranks the abuser first");
    Check(report.TotalObservations == 2 + 2_000 && report.DistinctKeys > 500, "AbuseTracker report counts");

    // TrackFirstSeen: false is the arm that leaves the Bloom filter null.
    var noFirstSeen = new AbuseTracker<int, Int32WangNaiveHasher>(new AbuseTrackerOptions { TrackFirstSeen = false });
    ObservationResult plain = noFirstSeen.Observe(7);
    Check(!noFirstSeen.TracksFirstSeen && !plain.IsFirstSeen, "AbuseTracker without first-seen tracking");
    bool firstSeenDisabledThrows = false;
    try { _ = noFirstSeen.HasProbablySeen(7); }
    catch (InvalidOperationException) { firstSeenDisabledThrows = true; }
    Check(firstSeenDisabledThrows, "AbuseTracker rejects HasProbablySeen when it is disabled");

    // Merge: the rate, distinct and first-seen structures combine exactly; the offenders re-observe.
    var shard = new AbuseTracker<int, Int32WangNaiveHasher>(new AbuseTrackerOptions { TrackFirstSeen = false });
    shard.Observe(7);
    noFirstSeen.Merge(shard);
    Check(noFirstSeen.EstimateCount(7) >= 2 && noFirstSeen.TotalObservations == 2,
        "AbuseTracker merge sums the rate sketch");
    noFirstSeen.Clear();
    Check(noFirstSeen.TotalObservations == 0 && noFirstSeen.EstimateCount(7) == 0, "AbuseTracker clear");

    // Striped: an array of lane trackers plus a merge-and-report over a value-typed key.
    var striped = new StripedAbuseTracker<int, Int32WangNaiveHasher>(laneCount: 4);
    for (int i = 0; i < 400; i++)
        striped.Observe(i % 4, 42);
    Check(striped.LaneCount == 4 && striped.Lane(0).TotalObservations == 100,
        "StripedAbuseTracker lane fan-out");

    AbuseReport<int> stripedReport = striped.Snapshot(3);
    Check(stripedReport.TotalObservations == 400 && stripedReport.Offenders[0].Key == 42,
        "StripedAbuseTracker merged report");
    Check(stripedReport.Offenders[0].EstimatedCount >= 400, "StripedAbuseTracker merged rate estimate");
    striped.Clear();
    Check(striped.Lane(0).TotalObservations == 0, "StripedAbuseTracker clear");

    // A second rollup reuses the merge target the first one parked, which must start it from empty.
    striped.Observe(1, 7);
    AbuseReport<int> reusedReport = striped.Snapshot(3);
    Check(reusedReport.TotalObservations == 1 && reusedReport.Offenders.Count == 1 && reusedReport.Offenders[0].Key == 7,
        "StripedAbuseTracker reused merge target");

    // The String* subclasses, a further pair of closed generics fixed by the package.
    var stringTracker = new StringAbuseTracker();
    Check(stringTracker.Observe("token-1").IsFirstSeen, "StringAbuseTracker observe");

    var stringStriped = new StringStripedAbuseTracker(laneCount: 2);
    stringStriped.Observe(1, "token-1");
    Check(stringStriped.Snapshot(1).TotalObservations == 1, "StringStripedAbuseTracker merged report");
}

// Celerity.Cardinality — Distinct / DedupFilter.
//
// The package whose point is a mode switch the compiler cannot make for you: Distinct holds an exact
// CeleritySet until the distinct count crosses the threshold, then rebuilds it into a HyperLogLog and
// drops the set. Both arms are live at run time, so ILC has to have compiled both instantiations, and
// Merge closes over a second Distinct of the same shape on either side of the promotion. DedupFilter
// wraps CuckooFilter, whose removability is what makes a sliding window expressible at all. Exercise the
// exact tier, the promotion, the merge in both directions, the mark/age-out window and the subclasses.
{
    var counter = new Distinct<int, Int32WangNaiveHasher>(exactThreshold: 64);
    for (int i = 0; i < 50; i++)
    {
        counter.Add(i);
        counter.Add(i); // a repeat must not move the count
    }

    Check(counter.IsExact && counter.Count() == 50 && counter.StandardError == 0d, "Distinct exact tier");
    Check(counter.Precision == Distinct<int, Int32WangNaiveHasher>.DefaultPrecision && counter.ExactThreshold == 64,
        "Distinct geometry");

    // Cross the threshold: the exact set is folded into a HyperLogLog and released.
    for (int i = 0; i < 5_000; i++) counter.Add(i);
    Check(!counter.IsExact && counter.StandardError > 0d, "Distinct promotes past the exact threshold");
    Check(Math.Abs(counter.Count() - 5_000d) / 5_000d < 0.1d, "Distinct estimate after promotion");

    // Merge an exact shard into an estimating one, then an estimating one into a fresh exact target.
    var exactShard = new Distinct<int, Int32WangNaiveHasher>(exactThreshold: 64);
    exactShard.Add(99_999);
    counter.Merge(exactShard);
    Check(!counter.IsExact && counter.Count() > 4_000, "Distinct merge from an exact shard");

    var target = new Distinct<int, Int32WangNaiveHasher>(exactThreshold: 64);
    target.Merge(counter);
    Check(!target.IsExact && target.Count() > 4_000, "Distinct merge promotes the target");

    counter.Clear();
    Check(counter.IsExact && counter.Count() == 0, "Distinct clear returns to the exact tier");

    var strings = new StringDistinct(exactThreshold: 8);
    strings.Add("alice");
    strings.Add("bob");
    strings.Add("alice");
    Check(strings.IsExact && strings.Count() == 2, "StringDistinct exact tier");

    // DedupFilter: mark-once, plus the Remove that ages a key out of the window.
    var dedup = new DedupFilter<long, Int64WangNaiveHasher>(expectedItems: 1_000);
    Check(dedup.TryMarkSeen(7L), "DedupFilter marks a new key");
    Check(!dedup.TryMarkSeen(7L), "DedupFilter rejects a duplicate");
    Check(dedup.Contains(7L) && dedup.Count == 1 && !dedup.IsFull && dedup.Capacity >= 1_000,
        "DedupFilter state");
    Check(dedup.Remove(7L) && dedup.TryMarkSeen(7L), "DedupFilter ages a key out of the window");

    var otherShard = new DedupFilter<long, Int64WangNaiveHasher>(expectedItems: 1_000);
    otherShard.TryMarkSeen(8L);
    dedup.UnionWith(otherShard);
    Check(dedup.Contains(8L) && dedup.Count == 2, "DedupFilter union");

    dedup.Clear();
    Check(dedup.Count == 0 && !dedup.Contains(7L), "DedupFilter clear");

    var stringDedup = new StringDedupFilter(expectedItems: 64, falsePositiveRate: 0.001d);
    Check(stringDedup.TryMarkSeen("request-1") && !stringDedup.TryMarkSeen("request-1"),
        "StringDedupFilter mark-once");
    Check(stringDedup.FalsePositiveRate > 0d && stringDedup.Capacity >= 64, "StringDedupFilter geometry");
}

if (failures == 0)
{
    Console.WriteLine("Celerity AOT smoke test: all checks passed.");
    return 0;
}

Console.Error.WriteLine($"Celerity AOT smoke test: {failures} check(s) failed.");
return 1;

// A hand-written struct comparer for the BTreeSet instantiation above: a second closed generic, so ILC
// compiles the constrained IComparer<int> call for a comparer other than DefaultComparer<int>.
internal readonly struct DescendingIntComparer : IComparer<int>
{
    public int Compare(int x, int y) => y.CompareTo(x);
}

// A hand-written struct comparer over a reference-typed key for the IntervalTree instantiation above, so its
// traversal is specialized for a key type ILC has no value-type layout to work from.
internal readonly struct DescendingStrings : IComparer<string>
{
    public int Compare(string? x, string? y) => string.CompareOrdinal(y, x);
}

// A hand-written monoid for the SegmentTree instantiation above: a reference-typed, non-commutative fold, so
// ILC compiles the constrained IMonoid<T> call for something other than the built-in numeric monoids.
internal readonly struct AotConcatMonoid : IMonoid<string>
{
    public string Identity => string.Empty;

    public string Combine(string left, string right) => left + right;
}

// A hand-written range action for the LazySegmentTree instantiation above: it sets every element of a range to
// one string, so over AotConcatMonoid a range of n elements becomes n copies — the action reads the node count.
internal readonly struct AotRepeatAssignAction : IRangeAction<string, string?>
{
    public string? Identity => null;

    public string? Compose(string? earlier, string? later) => later ?? earlier;

    public string Apply(string? update, string aggregate, int count) =>
        update is null ? aggregate : string.Concat(Enumerable.Repeat(update, count));
}

// The same idea for the SparseTable instantiation above, with the one difference that matters here: it
// implements IIdempotentMonoid<string>, so ILC compiles a constrained call reached through the derived
// interface. Concatenation could not serve — it is not idempotent — so this keeps the leftmost non-empty
// value, which is.
internal readonly struct AotFirstNonEmptyMonoid : IIdempotentMonoid<string>
{
    public string Identity => string.Empty;

    public string Combine(string left, string right) => left.Length != 0 ? left : right;
}

// A ushort-backed enum for the EnumSet instantiation above: a second closed generic whose
// Unsafe.SizeOf<TEnum> switch folds to a different constant, so ILC compiles the 2-byte arm as well as
// the 4-byte one DayOfWeek gives it.
internal enum AotWideEnum : ushort
{
    Low = 0,
    Mid = 300,
    High = 1_000,
}

// A sparse [Flags] enum for the EnumSet rejection above. The guard keys off the *value range*, not the
// attribute: Far exceeds EnumSetInfo.MaxSupportedValue, so the type initializer records a reason and the
// constructor throws rather than sizing a bit vector nobody wants. [Flags] is here because a power-of-two
// enum is the case the guard exists for, not because it is what trips it.
[Flags]
internal enum AotSparseFlags
{
    None = 0,
    First = 1 << 0,
    Far = 1 << 17,
}

// Hashes every key alike, so MinimalPerfectHash can place none of them in a level and must answer them all
// from its exact table.
internal readonly struct AotConstantHasher : IHashProvider<int>
{
    public int Hash(int key) => 0;
}

// A clock the TtlCache smoke test moves by hand; one timestamp tick is one TimeSpan tick.
internal sealed class AotManualClock : TimeProvider
{
    public long Now;

    public override long GetTimestamp() => Now;

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;
}
