using System.Reflection;
using System.Runtime.Loader;

namespace Celerity.Sentinel.Tests;

/// <summary>
/// Caller code that throws during <see cref="AbuseTracker{TKey, THasher}.Observe"/> must leave the tracker as it was,
/// and the tracker must run the hasher no more than it needs to (#734).
/// </summary>
/// <remarks>
/// <para>
/// <c>Observe</c> used to hand the key to each sketch in turn, and each hashed it again. A hasher that threw on a
/// later call left the key in some of the sketches but not in the others, nor in <c>TotalObservations</c>, and so
/// did a key whose <c>Equals</c> threw in the offender sketch's lookup. The key is now hashed once, up front, and
/// the sketches are fed that hash, so the last tests here pin that they still answer as they do for the key itself.
/// </para>
/// </remarks>
public class AbuseTrackerThrowingCallbackTests
{
    private const int KeySpan = 60;
    private const int Steps = 400;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Observe_ShouldLeaveTheTrackerUnchanged_WhicheverCallbackThrows_WithA32BitHasher(bool trackFirstSeen) =>
        AssertFailedObservesChangeNothing<Hasher32>(trackFirstSeen);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Observe_ShouldLeaveTheTrackerUnchanged_WhicheverCallbackThrows_WithA64BitHasher(bool trackFirstSeen) =>
        AssertFailedObservesChangeNothing<Hasher64>(trackFirstSeen);

    // Attempts each observation with the 1st, 2nd, 3rd, … callback armed to throw, until one attempt completes. A twin
    // that only sees the completed observations is the model, both after every failure and after the attempt that lands.
    private static void AssertFailedObservesChangeNothing<THasher>(bool trackFirstSeen)
        where THasher : struct, IHashProvider<Key>
    {
        AbuseTrackerOptions options = SmallOptions(trackFirstSeen);
        var tracker = new AbuseTracker<Key, THasher>(options);
        var twin = new AbuseTracker<Key, THasher>(options);
        var random = new Random(734);
        int failures = 0;
        for (int step = 0; step < Steps; step++)
        {
            // A few hot keys and a tail, so the offender sketch both finds keys and evicts them.
            var key = new Key(random.Next(3) == 0 ? random.Next(3) : random.Next(KeySpan));
            ObservationResult result;
            int failAt = 1;
            while (!TryObserve(tracker, key, failAt, out result))
            {
                AssertSame(twin, tracker, $"step {step}, callback {failAt} threw");
                failAt++;
            }

            failures += failAt - 1;
            Assert.Equal(twin.Observe(key), result);
            AssertSame(twin, tracker, $"step {step}, completed");
        }

        // The one hasher call of every step, and an Equals call in the steps whose key the offender sketch holds.
        Assert.True(failures > Steps, $"only {failures} failures were injected");
    }

    [Fact]
    public void Observe_ShouldHashTheKeyOnce()
    {
        var narrow = new AbuseTracker<Key, Hasher32>(SmallOptions(trackFirstSeen: true));
        var wide = new AbuseTracker<Key, Hasher64>(SmallOptions(trackFirstSeen: true));

        Assert.Equal(1, HasherCalls(() => narrow.Observe(new Key(7))));
        Assert.Equal(1, HasherCalls(() => wide.Observe(new Key(7))));
    }

    [Fact]
    public void MergeAndSnapshot_ShouldNotCallTheHasher()
    {
        var target = new AbuseTracker<Key, Hasher32>(SmallOptions(trackFirstSeen: true));
        var other = new AbuseTracker<Key, Hasher32>(SmallOptions(trackFirstSeen: true));
        for (int i = 0; i < 40; i++)
        {
            target.Observe(new Key(i % 7));
            other.Observe(new Key(i % 11));
        }

        AbuseReport<Key>? report = null;
        Assert.Equal(0, HasherCalls(() =>
        {
            target.Merge(other);
            report = target.Snapshot(3);
        }));

        Assert.Equal(80, report!.TotalObservations);
        Assert.Equal(3, report.Offenders.Count);
    }

    [Fact]
    public void Observe_ShouldNotAllocate()
    {
        // Generic code over a reference type is where a call can box its hasher, so ask through some.
        Assert.Equal(0, Quietest(() => AllocatedBy<string, StringFnV1AHasher>("client")));
        Assert.Equal(0, Quietest(() => AllocatedBy<string, StringXxHash3Hasher>("client")));

        static long AllocatedBy<TKey, THasher>(TKey key) where THasher : struct, IHashProvider<TKey>
        {
            var tracker = new AbuseTracker<TKey, THasher>(SmallOptions(trackFirstSeen: true));
            long before = 0;
            for (int i = 0; i < 100; i++)
            {
                // The first observations set up equality comparers, once per process.
                if (i == 2)
                    before = GC.GetAllocatedBytesForCurrentThread();
                tracker.Observe(key);
                tracker.EstimateCount(key);
                tracker.HasProbablySeen(key);
            }

            return GC.GetAllocatedBytesForCurrentThread() - before;
        }
    }

    /// <summary>
    /// The sketches box their hasher once per process, and the constructor makes sure that this has happened by the
    /// first <c>Observe</c>: a failed allocation there would leave the key in some of the sketches only. A second
    /// copy of the packages gives the test a first <c>Observe</c> whatever ran before it.
    /// </summary>
    [Fact]
    public void FirstObserve_ShouldNotAllocate_OnceTheOffenderSketchHasTheKey()
    {
        Assert.Equal(0, Quietest(() =>
        {
            Type probe = new SecondCopy()
                .LoadFromAssemblyPath(typeof(FirstObserve).Assembly.Location)
                .GetType(typeof(FirstObserve).FullName!, throwOnError: true)!;
            Assert.NotSame(typeof(FirstObserve), probe);
            return (long)probe.GetMethod(nameof(FirstObserve.Measure))!.Invoke(null, null)!;
        }));
    }

    /// <summary>
    /// Takes a measurement up to five times and returns the lowest result. A garbage collection that another test
    /// starts can charge a few KB to this thread within any one of them; what the code itself allocates is in all.
    /// </summary>
    private static long Quietest(Func<long> allocated)
    {
        long quietest = long.MaxValue;
        for (int i = 0; i < 5 && quietest != 0; i++)
            quietest = Math.Min(quietest, allocated());

        return quietest;
    }

    private sealed class SecondCopy : AssemblyLoadContext
    {
        // Everything that is not Celerity's own comes from the default context.
        protected override Assembly? Load(AssemblyName name) =>
            name.Name!.StartsWith("Celerity", StringComparison.Ordinal)
                ? LoadFromAssemblyPath(Path.Combine(AppContext.BaseDirectory, name.Name + ".dll"))
                : null;
    }

    private static class FirstObserve
    {
        private static long s_atLastEquals;

        /// <summary>Returns the bytes allocated between the last key comparison of a first observation and its end.</summary>
        public static long Measure()
        {
            var tracker = new AbuseTracker<ZeroKey, ZeroHasher>(SmallOptions(trackFirstSeen: true));
            tracker.Observe(default);
            long atEnd = GC.GetAllocatedBytesForCurrentThread();
            Assert.NotEqual(0, s_atLastEquals);
            return atEnd - s_atLastEquals;
        }

        // The offender sketch compares a key whose hash is 0 with its empty slot, and does so before it stores the key.
        private readonly struct ZeroKey : IEquatable<ZeroKey>
        {
            public bool Equals(ZeroKey other)
            {
                s_atLastEquals = GC.GetAllocatedBytesForCurrentThread();
                return true;
            }

            public override bool Equals(object? obj) => obj is ZeroKey;

            public override int GetHashCode() => 0;
        }

        private struct ZeroHasher : IHashProvider<ZeroKey>
        {
            // Goes through Celerity.Hashing, because coverage instrumentation allocates the first time each package
            // runs. The constructor has run the others by then.
            public int Hash(ZeroKey key) => default(Int32IdentityHasher).Hash(0);
        }
    }

    [Fact]
    public void KeysThatShareAHash_ShouldBeSeparateOffenders_WithA32BitHasher() =>
        AssertKeepsCollidingKeysApart<ConstantHasher32>();

    [Fact]
    public void KeysThatShareAHash_ShouldBeSeparateOffenders_WithA64BitHasher() =>
        AssertKeepsCollidingKeysApart<ConstantHasher64>();

    private static void AssertKeepsCollidingKeysApart<THasher>()
        where THasher : struct, IHashProvider<string>
    {
        var tracker = new AbuseTracker<string, THasher>(SmallOptions(trackFirstSeen: true));
        for (int i = 0; i < 8; i++)
            tracker.Observe(i < 3 ? "light" : "heavy");

        // The rate sketch only sees one hash, so both estimates are 8. The offender sketch knows how many of those
        // were certainly the key's own.
        Assert.Equal(
            [("heavy", 8, 3), ("light", 8, 5)],
            tracker.Snapshot(5).Offenders.Select(o => (o.Key, o.EstimatedCount, o.Error)).Order());
    }

    private struct ConstantHasher32 : IHashProvider<string>
    {
        public int Hash(string key) => 12345;
    }

    private struct ConstantHasher64 : IHashProvider<string>, IHashProvider64<string>
    {
        public int Hash(string key) => 12345;

        public ulong Hash64(string key) => 0x123456789ABCDEF0UL;
    }

    [Fact]
    public void Tracker_ShouldAnswerLikeSketchesFedTheKey_WithA32BitHasher() =>
        AssertMatchesSketches<string, StringFnV1AHasher>(i => i == 7 ? null! : $"key-{i}");

    [Fact]
    public void Tracker_ShouldAnswerLikeSketchesFedTheKey_WithA64BitHasher() =>
        AssertMatchesSketches<string, StringXxHash3Hasher>(i => i == 7 ? null! : $"key-{i}");

    [Fact]
    public void Tracker_ShouldAnswerLikeSketchesFedTheKey_WithValueTypeKeys() =>
        AssertMatchesSketches<int, Int32WangHasher>(i => i);

    // A null of a nullable value type does reach the hasher, in the sketches and so in the tracker.
    [Fact]
    public void Tracker_ShouldAnswerLikeSketchesFedTheKey_WithNullableValueTypeKeys() =>
        AssertMatchesSketches<int?, NullableHasher>(i => i == 7 ? null : i);

    private struct NullableHasher : IHashProvider<int?>
    {
        public int Hash(int? key) => key is int value ? default(Int32WangHasher).Hash(value) : -1;
    }

    private static void AssertMatchesSketches<TKey, THasher>(Func<int, TKey> keyOf)
        where THasher : struct, IHashProvider<TKey>
    {
        AbuseTrackerOptions options = SmallOptions(trackFirstSeen: true, offenderCapacity: 500);
        var tracker = new AbuseTracker<TKey, THasher>(options);
        var rate = new CountMinSketch<TKey, THasher>(options.RateEpsilon, 1d - options.RateConfidence);
        var distinct = new HyperLogLog<TKey, THasher>(options.DistinctPrecision);
        var firstSeen = new BloomFilter<TKey, THasher>(options.ExpectedDistinctKeys, options.FirstSeenFalsePositiveRate);
        var random = new Random(735);
        for (int step = 0; step < 2_000; step++)
        {
            TKey key = keyOf(random.Next(500));
            bool isNew = !firstSeen.Contains(key);
            firstSeen.Add(key);
            rate.Add(key);
            distinct.Add(key);
            Assert.Equal(new ObservationResult(isNew, rate.EstimateCount(key)), tracker.Observe(key));
        }

        // The sketches are small enough to be wrong about unseen keys, so agreeing here means agreeing on every hash.
        Assert.Equal(distinct.EstimateCardinality(), tracker.EstimateDistinctKeys());
        int falsePositives = 0;
        for (int i = 0; i < 2_000; i++)
        {
            TKey key = keyOf(i);
            Assert.Equal(rate.EstimateCount(key), tracker.EstimateCount(key));
            Assert.Equal(firstSeen.Contains(key), tracker.HasProbablySeen(key));
            falsePositives += i >= 500 && firstSeen.Contains(key) ? 1 : 0;
        }

        Assert.NotEqual(0, falsePositives);

        // Every key is monitored, so its offender count is exact, and the report raises it to the rate estimate.
        IReadOnlyList<Offender<TKey>> offenders = tracker.Snapshot(500).Offenders;
        Assert.True(offenders.Count > 400);
        Assert.All(offenders, offender => Assert.Equal(rate.EstimateCount(offender.Key), offender.EstimatedCount));

        // Two trackers that saw half the keys each merge into the same count, and forget it when cleared.
        var left = new AbuseTracker<TKey, THasher>(options);
        var right = new AbuseTracker<TKey, THasher>(options);
        for (int i = 0; i < 2_000; i++)
        {
            TKey key = keyOf(i);
            distinct.Add(key);
            (i % 2 == 0 ? left : right).Observe(key);
        }

        left.Merge(right);
        Assert.Equal(distinct.EstimateCardinality(), left.EstimateDistinctKeys());
        left.Clear();
        Assert.Equal(0, left.EstimateDistinctKeys());
    }

    /// <summary>
    /// HyperLogLog scales a large estimate up when its hasher gives only 32 bits, because distinct keys then share
    /// hashes. It decides that by the hasher's type, so the tracker must not pass a 32-bit hash off as a 64-bit one.
    /// </summary>
    [Fact]
    public void EstimateDistinctKeys_ShouldKeepTheLargeRangeCorrection_WithA32BitHasher()
    {
        // One code for each of the 16 registers at precision 4. Mixed to 64 bits, each has at least 23 zero bits
        // below its register bits, which a register otherwise only reaches after millions of distinct keys.
        int[] codes =
        [
            461173847, 201951168, 242890867, 5861527, 60866988, 246457805, 13017840, 27341123,
            69047786, 59873345, 104508191, 193630914, 52505544, 26421415, 78860417, 249354251,
        ];
        var tracker = new AbuseTracker<int, Int32IdentityHasher>(new AbuseTrackerOptions { DistinctPrecision = 4 });
        var distinct = new HyperLogLog<int, Int32IdentityHasher>(4);
        foreach (int code in codes)
        {
            tracker.Observe(code);
            distinct.Add(code);
        }

        // Without the correction the estimate would be about 281.9 million.
        Assert.Equal(291_570_490, distinct.EstimateCardinality());
        Assert.Equal(distinct.EstimateCardinality(), tracker.EstimateDistinctKeys());
    }

    [Fact]
    public void NullKey_ShouldBeTracked_WithoutCallingTheHasher()
    {
        // Both string hashers throw on null.
        AssertTracksNull<StringFnV1AHasher>();
        AssertTracksNull<StringXxHash3Hasher>();

        static void AssertTracksNull<THasher>() where THasher : struct, IHashProvider<string>
        {
            var tracker = new AbuseTracker<string, THasher>(SmallOptions(trackFirstSeen: true));
            Assert.True(tracker.Observe(null!).IsFirstSeen);
            Assert.Equal(new ObservationResult(isFirstSeen: false, estimatedCount: 2), tracker.Observe(null!));
            Assert.Equal(2, tracker.EstimateCount(null!));
            Assert.True(tracker.HasProbablySeen(null!));
            Assert.Null(Assert.Single(tracker.Snapshot(5).Offenders).Key);
        }
    }

    // Small enough that KeySpan keys stress every structure: evictions, shared counters and, with a 32-bit hasher,
    // first-seen false positives.
    private static AbuseTrackerOptions SmallOptions(bool trackFirstSeen, int offenderCapacity = 5) => new()
    {
        RateEpsilon = 0.1,
        RateConfidence = 0.8,
        OffenderCapacity = offenderCapacity,
        DistinctPrecision = 6,
        TrackFirstSeen = trackFirstSeen,
        ExpectedDistinctKeys = 200,
        FirstSeenFalsePositiveRate = 0.1,
    };

    private static bool TryObserve<THasher>(AbuseTracker<Key, THasher> tracker, Key key, int failAt, out ObservationResult result)
        where THasher : struct, IHashProvider<Key>
    {
        Callbacks.UntilThrow = failAt;
        try
        {
            result = tracker.Observe(key);
            return true;
        }
        catch (InjectedException)
        {
            result = default;
            return false;
        }
        finally
        {
            Callbacks.UntilThrow = 0;
        }
    }

    private static int HasherCalls(Action action)
    {
        int before = Callbacks.HasherCalls;
        action();
        return Callbacks.HasherCalls - before;
    }

    private static void AssertSame<THasher>(AbuseTracker<Key, THasher> expected, AbuseTracker<Key, THasher> actual, string when)
        where THasher : struct, IHashProvider<Key>
    {
        Assert.True(expected.TotalObservations == actual.TotalObservations, $"{when}: TotalObservations");
        Assert.True(expected.EstimateDistinctKeys() == actual.EstimateDistinctKeys(), $"{when}: distinct keys");
        for (int id = 0; id < KeySpan; id++)
        {
            var key = new Key(id);
            Assert.True(expected.EstimateCount(key) == actual.EstimateCount(key), $"{when}: rate of {id}");
            if (expected.TracksFirstSeen)
                Assert.True(expected.HasProbablySeen(key) == actual.HasProbablySeen(key), $"{when}: first-seen of {id}");
        }

        Assert.True(
            Describe(expected.Snapshot(10)).SequenceEqual(Describe(actual.Snapshot(10))), $"{when}: offenders");

        static IEnumerable<(int, long, long)> Describe(AbuseReport<Key> report) =>
            report.Offenders.Select(o => (o.Key.Id, o.EstimatedCount, o.Error));
    }

    private sealed class InjectedException : Exception;

    // The sketches use default(THasher), so the countdown cannot live in the hasher; [ThreadStatic] keeps it private
    // to the running test.
    private static class Callbacks
    {
        /// <summary>The number of callbacks until one throws: 1 fails the next. 0 never throws.</summary>
        [ThreadStatic]
        public static int UntilThrow;

        [ThreadStatic]
        public static int HasherCalls;

        public static void Tick()
        {
            if (UntilThrow > 0 && --UntilThrow == 0)
                throw new InjectedException();
        }

        public static int Hash(Key key)
        {
            HasherCalls++;
            Tick();
            return key.Id * 31;
        }
    }

    private readonly struct Key(int id) : IEquatable<Key>
    {
        public int Id { get; } = id;

        public bool Equals(Key other)
        {
            Callbacks.Tick();
            return Id == other.Id;
        }

        public override bool Equals(object? obj) => obj is Key other && Equals(other);

        public override int GetHashCode() => Id;
    }

    private struct Hasher32 : IHashProvider<Key>
    {
        public int Hash(Key key) => Callbacks.Hash(key);
    }

    private struct Hasher64 : IHashProvider<Key>, IHashProvider64<Key>
    {
        public int Hash(Key key) => Callbacks.Hash(key);

        public ulong Hash64(Key key) => (ulong)Callbacks.Hash(key) * 0x9E3779B97F4A7C15UL;
    }
}
