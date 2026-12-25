using System.Collections;
using Celerity.Primitives;
using Celerity.Statistics;

namespace Celerity.Tests.Statistics;

/// <summary>
/// Behavioural tests for <see cref="ReservoirSampler{T, TRng}"/> — the fill phase, the
/// Algorithm&#160;L skip phase, the uniformity the whole thing exists to provide, seeded
/// reproducibility, and the two degenerate ends of the skip arithmetic that a real generator
/// will not reach on its own.
/// </summary>
public class ReservoirSamplerTests
{
    /// <summary>
    /// A generator that cycles a fixed script of 64-bit words. It exists to drive the
    /// acceptance weight down far faster than a real generator would, so the collapsed-weight
    /// path is reached in a few hundred items rather than a few hundred million.
    /// </summary>
    private struct ScriptedRandom : IRandomSource
    {
        private readonly ulong[] _script;
        private int _position;

        public ScriptedRandom(ulong[] script)
        {
            _script = script;
            _position = 0;
        }

        public ulong NextUInt64()
        {
            ulong value = _script[_position % _script.Length];
            _position++;
            return value;
        }
    }

    [Fact]
    public void Constructor_ShouldStartEmpty()
    {
        var sampler = new ReservoirSampler<int>(capacity: 4, seed: 7UL);

        Assert.Equal(4, sampler.Capacity);
        Assert.Equal(0, sampler.Count);
        Assert.Equal(0, sampler.TotalSeen);
        Assert.False(sampler.IsFull);
        Assert.True(sampler.Sample.IsEmpty);
    }

    [Fact]
    public void Add_ShouldRetainEveryItem_UntilTheReservoirIsFull()
    {
        var sampler = new ReservoirSampler<int>(capacity: 3, seed: 1UL);

        Assert.True(sampler.Add(10));
        Assert.True(sampler.Add(20));
        Assert.False(sampler.IsFull);
        Assert.True(sampler.Add(30));

        Assert.True(sampler.IsFull);
        Assert.Equal(3, sampler.Count);
        Assert.Equal(3, sampler.TotalSeen);
        Assert.Equal(new[] { 10, 20, 30 }, sampler.Sample.ToArray());
    }

    [Fact]
    public void Add_ShouldKeepTheSampleSizeFixed_OnceTheReservoirIsFull()
    {
        var sampler = new ReservoirSampler<int>(capacity: 8, seed: 99UL);

        for (int i = 0; i < 10_000; i++)
        {
            sampler.Add(i);
        }

        Assert.Equal(8, sampler.Count);
        Assert.Equal(8, sampler.Capacity);
        Assert.Equal(10_000, sampler.TotalSeen);
        Assert.All(sampler.Sample.ToArray(), item => Assert.InRange(item, 0, 9_999));
        Assert.Equal(8, sampler.Sample.ToArray().Distinct().Count());
    }

    [Fact]
    public void Add_ShouldReportBothRetainedAndDiscardedItems_OnceTheReservoirIsFull()
    {
        var sampler = new ReservoirSampler<int>(capacity: 4, seed: 12345UL);
        for (int i = 0; i < 4; i++)
        {
            sampler.Add(i);
        }

        int retained = 0;
        int discarded = 0;
        for (int i = 4; i < 2_000; i++)
        {
            if (sampler.Add(i))
            {
                retained++;
            }
            else
            {
                discarded++;
            }
        }

        Assert.True(retained > 0, "Expected at least one replacement over 2,000 items.");
        Assert.True(discarded > retained, "Algorithm L should skip far more items than it keeps.");
    }

    [Fact]
    public void Add_ShouldProduceAUniformSample_OverManyIndependentRuns()
    {
        const int StreamLength = 50;
        const int Capacity = 5;
        const int Trials = 5_000;

        int[] selections = new int[StreamLength];
        for (int trial = 0; trial < Trials; trial++)
        {
            var sampler = new ReservoirSampler<int>(Capacity, (ulong)trial * 0x9E3779B97F4A7C15UL);
            for (int i = 0; i < StreamLength; i++)
            {
                sampler.Add(i);
            }

            foreach (int item in sampler.Sample)
            {
                selections[item]++;
            }
        }

        // Each item should be retained with probability Capacity / StreamLength, so about 500
        // times over 5,000 trials. The bound is ±20%, roughly 4.7 standard deviations.
        int expected = Trials * Capacity / StreamLength;
        for (int i = 0; i < StreamLength; i++)
        {
            Assert.InRange(selections[i], (int)(expected * 0.8), (int)(expected * 1.2));
        }
    }

    [Fact]
    public void Add_ShouldProduceTheSameSample_ForTheSameSeedAndStream()
    {
        static int[] Run(ulong seed)
        {
            var sampler = new ReservoirSampler<int>(capacity: 16, seed: seed);
            for (int i = 0; i < 5_000; i++)
            {
                sampler.Add(i);
            }

            return sampler.Sample.ToArray();
        }

        Assert.Equal(Run(2026UL), Run(2026UL));
        Assert.NotEqual(Run(2026UL), Run(2027UL));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    [InlineData(100)]
    public void Add_ShouldKeepTheDrawOrder_ThatSeededSamplesDependOn(int capacity)
    {
        // Algorithm L written out on a second generator with the same seed: weight, then skip, once the
        // reservoir is full; slot, weight, skip for each replacement. Any other order is just as random
        // but gives every existing seed a different sample.
        for (ulong seed = 1; seed <= 20; seed++)
        {
            var sampler = new ReservoirSampler<int>(capacity, seed);
            var rng = new Pcg32(seed);

            double NextUnitInterval() => ((rng.NextUInt64() >> 12) + 0.5d) / (1UL << 52);
            double NextSkip(double logWeight) => Math.Floor(Math.Log(NextUnitInterval()) / Math.Log(1d - Math.Exp(logWeight)));

            int[] expected = [.. Enumerable.Range(0, capacity)];
            double logWeight = Math.Log(NextUnitInterval()) / capacity;
            double next = capacity + NextSkip(logWeight);

            for (int i = 0; i < 20_000; i++)
            {
                Assert.Equal(i < capacity || i == next, sampler.Add(i));

                if (i >= capacity && i == next)
                {
                    expected[rng.NextInt(capacity)] = i;
                    logWeight += Math.Log(NextUnitInterval()) / capacity;
                    next = i + 1 + NextSkip(logWeight);
                }
            }

            Assert.Equal(expected, sampler.Sample.ToArray());
        }
    }

    [Fact]
    public void Add_ShouldAcceptASpan_AndSampleItInOrder()
    {
        int[] stream = [.. Enumerable.Range(0, 1_000)];

        var sampler = new ReservoirSampler<int>(capacity: 10, seed: 5UL);
        sampler.Add(stream);

        var oneAtATime = new ReservoirSampler<int>(capacity: 10, seed: 5UL);
        foreach (int item in stream)
        {
            oneAtATime.Add(item);
        }

        Assert.Equal(oneAtATime.Sample.ToArray(), sampler.Sample.ToArray());
        Assert.Equal(1_000, sampler.TotalSeen);
    }

    [Fact]
    public void Indexer_ShouldReturnTheRetainedItems()
    {
        var sampler = new ReservoirSampler<string>(capacity: 3, seed: 3UL);
        sampler.Add("a");
        sampler.Add("b");

        Assert.Equal("a", sampler[0]);
        Assert.Equal("b", sampler[1]);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(2)]
    public void Indexer_ShouldThrow_WhenTheIndexIsOutsideTheRetainedSample(int index)
    {
        var sampler = new ReservoirSampler<int>(capacity: 5, seed: 3UL);
        sampler.Add(1);
        sampler.Add(2);

        Assert.Throws<ArgumentOutOfRangeException>(() => sampler[index]);
    }

    [Fact]
    public void GetEnumerator_ShouldYieldExactlyTheRetainedItems()
    {
        var sampler = new ReservoirSampler<int>(capacity: 4, seed: 8UL);
        sampler.Add(1);
        sampler.Add(2);
        sampler.Add(3);

        Assert.Equal(new[] { 1, 2, 3 }, sampler.ToArray());

        List<object?> viaNonGeneric = [];
        foreach (object? item in (IEnumerable)sampler)
        {
            viaNonGeneric.Add(item);
        }

        Assert.Equal(new object?[] { 1, 2, 3 }, viaNonGeneric);
    }

    [Fact]
    public void GetEnumerator_ShouldThrow_WhenAnItemIsAddedMidEnumeration()
    {
        var sampler = new ReservoirSampler<int>(capacity: 4, seed: 8UL);
        sampler.Add(1);
        sampler.Add(2);

        using IEnumerator<int> enumerator = sampler.GetEnumerator();
        Assert.True(enumerator.MoveNext());

        // Still filling, so this appends — before the fix the walk went on to yield it.
        Assert.True(sampler.Add(3));

        Assert.Throws<InvalidOperationException>(() => enumerator.MoveNext());
    }

    [Fact]
    public void GetEnumerator_ShouldThrow_EvenWhenTheAddedItemIsDiscarded()
    {
        // An all-zero script draws the smallest unit value, 2^-53, so the first skip after the
        // reservoir fills is some 358,000 items and the next Add is discarded on any runtime — no
        // ulp of Math.Log can close that gap, where a seed's outcome is not portable.
        var sampler = new ReservoirSampler<int, ScriptedRandom>(capacity: 4, new ScriptedRandom([0UL]));
        for (int i = 0; i < 4; i++)
        {
            sampler.Add(i);
        }

        using IEnumerator<int> enumerator = sampler.GetEnumerator();
        Assert.True(enumerator.MoveNext());

        int[] before = sampler.Sample.ToArray();
        Assert.False(sampler.Add(-1));
        Assert.Equal(before, sampler.Sample.ToArray());

        // The sample did not change, but whether it would was a random draw; failing either way
        // keeps a loop that adds while it reads from passing only on the runs that got lucky.
        Assert.Throws<InvalidOperationException>(() => enumerator.MoveNext());
    }

    [Fact]
    public void GetEnumerator_ShouldThrow_WhenTheSamplerIsClearedMidEnumeration()
    {
        var sampler = new ReservoirSampler<int>(capacity: 4, seed: 8UL);
        sampler.Add(1);
        sampler.Add(2);

        using IEnumerator<int> enumerator = sampler.GetEnumerator();
        Assert.True(enumerator.MoveNext());

        sampler.Clear();

        Assert.Throws<InvalidOperationException>(() => enumerator.MoveNext());
    }

    [Fact]
    public void GetEnumerator_ShouldThrow_WhenModifiedBeforeTheFirstMoveNext()
    {
        var sampler = new ReservoirSampler<int>(capacity: 4, seed: 8UL);
        sampler.Add(1);

        using IEnumerator<int> enumerator = sampler.GetEnumerator();
        sampler.Add(2);

        Assert.Throws<InvalidOperationException>(() => enumerator.MoveNext());
    }

    [Fact]
    public void GetEnumerator_ShouldThrow_WhenModifiedAfterTheLastItem()
    {
        var sampler = new ReservoirSampler<int>(capacity: 4, seed: 8UL);
        sampler.Add(1);

        using IEnumerator<int> enumerator = sampler.GetEnumerator();
        Assert.True(enumerator.MoveNext());
        sampler.Add(2);

        // The walk had one item left to report — none — and must not report "done" over a
        // sample that grew under it.
        Assert.Throws<InvalidOperationException>(() => enumerator.MoveNext());
    }

    [Fact]
    public void GetEnumerator_ShouldThrow_WhenModifiedAfterTheWalkHasFinished()
    {
        var sampler = new ReservoirSampler<int>(capacity: 4, seed: 8UL);
        sampler.Add(1);

        using IEnumerator<int> enumerator = sampler.GetEnumerator();
        Assert.True(enumerator.MoveNext());
        Assert.False(enumerator.MoveNext());
        Assert.False(enumerator.MoveNext());

        sampler.Add(2);

        // A compiler-generated iterator goes terminal after its first false and would keep
        // returning false here; List<T>'s enumerator throws, and so must this one.
        Assert.Throws<InvalidOperationException>(() => enumerator.MoveNext());
    }

    [Fact]
    public void Enumerator_ShouldExposeTheCurrentItem_AndDefaultOutsideTheWalk()
    {
        var sampler = new ReservoirSampler<string>(capacity: 4, seed: 8UL);
        sampler.Add("a");

        using IEnumerator<string> enumerator = sampler.GetEnumerator();
        Assert.Null(enumerator.Current);

        Assert.True(enumerator.MoveNext());
        Assert.Equal("a", enumerator.Current);
        Assert.Equal("a", ((IEnumerator)enumerator).Current);

        Assert.False(enumerator.MoveNext());
        Assert.Null(enumerator.Current);
    }

    [Fact]
    public void Enumerator_Reset_ShouldRestartTheWalk()
    {
        var sampler = new ReservoirSampler<int>(capacity: 4, seed: 8UL);
        sampler.Add(1);
        sampler.Add(2);

        using IEnumerator<int> enumerator = sampler.GetEnumerator();
        Assert.True(enumerator.MoveNext());
        Assert.True(enumerator.MoveNext());
        Assert.False(enumerator.MoveNext());

        enumerator.Reset();

        Assert.True(enumerator.MoveNext());
        Assert.Equal(1, enumerator.Current);
    }

    [Fact]
    public void Enumerator_Reset_ShouldThrow_WhenTheSamplerWasModified()
    {
        var sampler = new ReservoirSampler<int>(capacity: 4, seed: 8UL);
        sampler.Add(1);

        using IEnumerator<int> enumerator = sampler.GetEnumerator();
        sampler.Clear();

        Assert.Throws<InvalidOperationException>(() => enumerator.Reset());
    }

    [Fact]
    public void Clear_ShouldDiscardTheSampleAndTheStreamPosition()
    {
        var sampler = new ReservoirSampler<int>(capacity: 3, seed: 11UL);
        for (int i = 0; i < 100; i++)
        {
            sampler.Add(i);
        }

        sampler.Clear();

        Assert.Equal(0, sampler.Count);
        Assert.Equal(0, sampler.TotalSeen);
        Assert.False(sampler.IsFull);

        sampler.Add(-1);
        Assert.Equal(1, sampler.Count);
        Assert.Equal(-1, sampler[0]);
    }

    [Fact]
    public void Add_ShouldCloseTheReservoir_WhenTheDrawnSkipOutgrowsTheStream()
    {
        // The skip is |log(u)| / w, so it saturates when the acceptance weight is small and the
        // draw is not. Reaching that needs the weight driven down without the stream having to
        // traverse the skips in between — decay alone cannot do it, because the skip grows as
        // the weight shrinks and the stream stops arriving at the next index long before the
        // quotient leaves long's range.
        //
        // So the script forces it in two replacements. A minimum draw (0) is a weight factor of
        // 2^-53; a maximum draw is a skip numerator of 2^-53, which keeps the first skip at 1.
        // The second replacement multiplies the weight to 2^-106 and then draws the *largest*
        // numerator, |log(2^-53)| = 36.7, putting the quotient at about 3e33.
        //
        // A replacement draws three times (slot, weight, skip) and the fill draws the last two,
        // so a five-word cycle gives each draw its role.
        var sampler = new ReservoirSampler<int, ScriptedRandom>(
            1,
            new ScriptedRandom([0UL, ulong.MaxValue, 0UL, 0UL, 0UL]));

        for (int i = 0; i < 10; i++)
        {
            sampler.Add(i);
        }

        Assert.Equal(10, sampler.TotalSeen);
        Assert.Equal(1, sampler.Count);

        int frozenAt = sampler[0];
        for (int i = 10; i < 200; i++)
        {
            Assert.False(sampler.Add(i), $"item {i} was accepted after the skip saturated");
        }

        Assert.Equal(frozenAt, sampler[0]);
        Assert.Equal(200, sampler.TotalSeen);
    }

    [Fact]
    public void Add_ShouldNotResumeReplacing_WhenTheStreamRunsPastAnySaturatedSkip()
    {
        // The closed reservoir is an index no position can occupy, not a large-but-real skip.
        // A truncated skip would sit at a genuine position that a long enough stream reaches,
        // taking a replacement the algorithm never sampled — and this asserts the sampler is
        // closed rather than postponed, by driving it far past where a truncated skip would
        // have landed relative to the stream it has actually seen.
        const ulong ThreeQuarters = 6_755_399_441_055_744UL << 11;
        var sampler = new ReservoirSampler<int, ScriptedRandom>(
            1,
            new ScriptedRandom([0UL, ulong.MaxValue, 0UL, 0UL, 0UL]));

        for (int i = 0; i < 10; i++)
        {
            sampler.Add(i);
        }

        int closedAt = sampler[0];

        for (int i = 10; i < 20_000; i++)
        {
            Assert.False(sampler.Add(i), $"item {i} was accepted after the reservoir closed");
        }

        Assert.Equal(closedAt, sampler[0]);
        Assert.Equal(20_000, sampler.TotalSeen);

        // And a sampler that has not saturated is unaffected by the same change.
        var ordinary = new ReservoirSampler<int, ScriptedRandom>(2, new ScriptedRandom([ThreeQuarters]));
        for (int i = 0; i < 1_000; i++)
        {
            ordinary.Add(i);
        }

        Assert.Equal(2, ordinary.Count);
        Assert.Equal(1_000, ordinary.TotalSeen);
    }

    [Fact]
    public void NextUnitInterval_ShouldNeverProduceZeroOrOne_ForTheExtremeDraws()
    {
        // Both logarithms in the skip arithmetic are undefined at zero, and a weight of exactly
        // one divides by log(0). The draw is a half-offset grid precisely so neither endpoint is
        // reachable, and the weight is carried as its logarithm so no draw has to be clamped
        // back off them either.
        //
        // The capacities matter: the top-end draws that a directly-held weight would have
        // rounded to 1 span a range proportional to the capacity, so 64 is where that collapse
        // was widest and 1 is where the skip arithmetic is most extreme.
        foreach (int capacity in new[] { 1, 4, 64 })
        {
            foreach (ulong bits in new[] { 0UL, ulong.MaxValue })
            {
                var sampler = new ReservoirSampler<int, ScriptedRandom>(
                    capacity,
                    new ScriptedRandom([bits]));

                for (int i = 0; i < 1_000; i++)
                {
                    sampler.Add(i);
                }

                Assert.Equal(capacity, sampler.Count);
                Assert.Equal(1_000, sampler.TotalSeen);
                Assert.All(sampler.Sample.ToArray(), item => Assert.InRange(item, 0, 999));
                Assert.Equal(capacity, sampler.Sample.ToArray().Distinct().Count());
            }
        }
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(1, true)]
    [InlineData(4, false)]
    [InlineData(4, true)]
    public void Add_ShouldLeaveNoTrace_WhenTheRandomSourceThrows(int capacity, bool asSpan)
    {
        // A healthy run: what each offer returned, and where the generator stood before it.
        int[] items = Enumerable.Range(0, 300).ToArray();
        var healthy = new FlakyRandom.State(seed: 7);
        var expected = new ReservoirSampler<int, FlakyRandom>(capacity, new FlakyRandom(healthy));
        var starts = new (Pcg32 Generator, int Draws)[items.Length];
        var retained = new bool[items.Length];
        foreach (int item in items)
        {
            starts[item] = healthy.Position;
            retained[item] = expected.Add(item);
        }

        // Then fail each of its draws in turn. Offering the item again from the same point in the
        // generator must give the healthy run, which it cannot if the throw left anything behind.
        for (int failAt = 0; failAt < healthy.Draws; failAt++)
        {
            int failing = Array.FindLastIndex(starts, start => start.Draws <= failAt);
            var state = new FlakyRandom.State(seed: 7) { FailAt = failAt };
            var sampler = new ReservoirSampler<int, FlakyRandom>(capacity, new FlakyRandom(state));

            if (asSpan)
            {
                // The items before the one it throws on have been offered.
                Assert.Throws<FlakyRandom.NoEntropyException>(() => sampler.Add(items));
                Assert.Equal(failing, sampler.TotalSeen);

                state.Position = starts[failing];
                sampler.Add(items.AsSpan(failing));
            }
            else
            {
                Assert.Equal(retained.Take(failing), items.Take(failing).Select(sampler.Add).ToArray());

                int[] before = sampler.Sample.ToArray();
                using IEnumerator<int> live = sampler.GetEnumerator();
                Assert.Throws<FlakyRandom.NoEntropyException>(() => sampler.Add(failing));

                Assert.Equal(failing, sampler.TotalSeen);
                Assert.Equal(before, sampler.Sample.ToArray());
                Assert.Equal(before.Length > 0, live.MoveNext());

                state.Position = starts[failing];
                Assert.Equal(retained.Skip(failing), items.Skip(failing).Select(sampler.Add).ToArray());
            }

            Assert.Equal(items.Length, sampler.TotalSeen);
            Assert.Equal(expected.Sample.ToArray(), sampler.Sample.ToArray());
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void Add_ShouldGoOnAsIfTheItemHadNotBeenOffered_WhenTheRandomSourceThrows(int capacity)
    {
        var healthy = new FlakyRandom.State(seed: 7);
        new ReservoirSampler<int, FlakyRandom>(capacity, new FlakyRandom(healthy)).Add(Enumerable.Range(0, 300).ToArray());

        for (int failAt = 0; failAt < healthy.Draws; failAt++)
        {
            var state = new FlakyRandom.State(seed: 7) { FailAt = failAt };
            var sampler = new ReservoirSampler<int, FlakyRandom>(capacity, new FlakyRandom(state));
            var twin = new ReservoirSampler<int, FlakyRandom>(capacity, new FlakyRandom(new FlakyRandom.State(seed: 7)));

            for (int item = 0; item < 300; item++)
            {
                (Pcg32 Generator, int Draws) start = state.Position;
                bool retained;
                try
                {
                    retained = sampler.Add(item);
                }
                catch (FlakyRandom.NoEntropyException)
                {
                    // The twin never sees this item, and its generator has not moved.
                    state.Position = start;
                    continue;
                }

                Assert.Equal(twin.Add(item), retained);
            }

            Assert.Equal(299, sampler.TotalSeen);
            Assert.Equal(twin.Sample.ToArray(), sampler.Sample.ToArray());
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void Add_AfterClear_ShouldSampleLikeANewSampler_WithTheSameGenerator(int capacity)
    {
        for (ulong seed = 1; seed <= 20; seed++)
        {
            var state = new FlakyRandom.State(seed);
            var cleared = new ReservoirSampler<int, FlakyRandom>(capacity, new FlakyRandom(state));
            cleared.Add(Enumerable.Range(0, 2_000).ToArray());
            cleared.Clear();

            var fresh = new ReservoirSampler<int, FlakyRandom>(
                capacity,
                new FlakyRandom(new FlakyRandom.State(seed) { Position = state.Position }));

            for (int item = 0; item < 5_000; item++)
            {
                Assert.Equal(fresh.Add(item), cleared.Add(item));
            }

            Assert.Equal(fresh.Sample.ToArray(), cleared.Sample.ToArray());
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Add_ShouldThrow_WhenTheRandomSourceChangesTheSampler(bool addAfterClear)
    {
        // Two draws for the item that fills the reservoir, then three for each that replaces one.
        for (int draw = 0; draw < 8; draw++)
        {
            var state = new FlakyRandom.State(seed: 3);
            var sampler = new ReservoirSampler<int, FlakyRandom>(2, new FlakyRandom(state));
            long seen = 0;
            state.OnDraw = () =>
            {
                if (state.Draws == draw)
                {
                    state.OnDraw = null;
                    sampler.Clear();
                    if (addAfterClear)
                    {
                        sampler.Add(-1);
                    }

                    seen = sampler.TotalSeen;
                }
            };

            Assert.Throws<InvalidOperationException>(() => sampler.Add(Enumerable.Range(0, 1_000).ToArray()));

            // What the random source did stands, nothing else happened, and sampling goes on.
            Assert.Equal(seen, sampler.TotalSeen);
            Assert.Equal(Math.Min(2, seen), sampler.Count);
            Assert.Contains(true, Enumerable.Range(0, 1_000).Select(sampler.Add).Skip(2));
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void Add_ShouldRefuseAnItem_ThatTheRandomSourceOffersDuringADraw(int capacity)
    {
        // The source offers an item during every draw. Taking it would need another draw, and so on without end.
        int[] items = Enumerable.Range(0, 300).ToArray();
        var expected = new ReservoirSampler<int, FlakyRandom>(capacity, new FlakyRandom(new FlakyRandom.State(seed: 7)));
        expected.Add(items);

        var state = new FlakyRandom.State(seed: 7);
        var sampler = new ReservoirSampler<int, FlakyRandom>(capacity, new FlakyRandom(state));
        int depth = 0;
        state.OnDraw = () =>
        {
            Assert.Equal(0, depth++);
            Assert.Throws<InvalidOperationException>(() => sampler.Add(-1));
            depth--;
        };

        // The source handles the exception and carries on, so what it tried leaves no trace.
        sampler.Add(items);
        Assert.Equal(items.Length, sampler.TotalSeen);
        Assert.Equal(expected.Sample.ToArray(), sampler.Sample.ToArray());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-3)]
    public void Constructor_ShouldThrow_WhenTheCapacityIsNotPositive(int capacity)
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new ReservoirSampler<int>(capacity, seed: 1UL));

        Assert.Throws<ArgumentOutOfRangeException>(
            () => new ReservoirSampler<int, Pcg32>(capacity, new Pcg32(1UL)));
    }
}
