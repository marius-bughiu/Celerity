using System.Collections;
using System.Runtime.CompilerServices;
using Celerity.Primitives;

namespace Celerity.Statistics;

/// <summary>
/// A fixed-size uniform random sample of a stream whose length is not known in advance,
/// parameterized on a custom <see cref="IRandomSource"/> implementation.
/// </summary>
/// <remarks>
/// <para>
/// After any number of items have passed through it, the retained sample is a uniformly
/// random subset of everything seen: each of the <c>n</c> items has probability
/// <c>k / n</c> of being one of the <c>k</c> retained. The sampler never needs to know
/// <c>n</c> in advance and never stores more than <c>k</c> items, so it summarizes a stream
/// that does not fit in memory — or one that has no end.
/// </para>
/// <para>
/// The BCL has no sampler. <c>OrderBy(_ =&gt; Random.Shared.Next()).Take(k)</c>, the usual
/// substitute, materializes and sorts the entire sequence: <c>O(n)</c> memory and
/// <c>O(n log n)</c> time to produce <c>k</c> items, and it cannot run at all on a stream.
/// </para>
/// <para>
/// This is Li's <strong>Algorithm L</strong>, not the textbook Algorithm R. Algorithm R draws
/// one random number per item; Algorithm L draws a geometric <em>skip</em> and jumps over the
/// items that cannot win, so it makes <c>O(k · log(n / k))</c> draws over the whole stream
/// instead of <c>n</c>. As algorithms both are exactly uniform — the difference is only the
/// cost. The skip counter is maintained inside <see cref="Add(T)"/>, so the sampler is still
/// fed one item at a time and a caller does not have to be able to skip forward in its source.
/// </para>
/// <para>
/// <strong>Uniform to the precision of the generator, not beyond it.</strong> Algorithm L's
/// retention probabilities are exact in real arithmetic, but the skip is drawn by comparing
/// logarithms of draws taken from a 2^52-point grid, so each decision lands within about
/// <c>2^-53</c> of its true probability. On a two-item stream at capacity 1, for instance, the
/// second item is retained exactly when <c>U₁ + U₂ &gt; 1</c>; the tie at <c>1</c> has nonzero
/// mass on a discrete grid, so the realized probability differs from <c>½</c> by about
/// <c>2^-53</c>. Which way that tie falls is decided by the last bit of the library
/// logarithms and is not fixed across runtimes — the same reason this type promises no
/// cross-platform reproducibility. Algorithm R would have none of this, its decision being an
/// exact integer comparison with no floating point anywhere, but it costs a draw per item,
/// which is the entire reason this type is Algorithm L. The deviation sits some fourteen
/// orders of magnitude below the sampling noise a k-item sample already carries.
/// </para>
/// <para>
/// Sampling is <strong>seeded</strong>: the sampler owns a seedable struct PRNG from
/// <c>Celerity.Primitives</c>, so the same seed and the same stream produce the same sample on
/// the same runtime and platform — reproducible runs, reproducible tests, a reproducible
/// investigation of a sample somebody kept. <see cref="ReservoirSampler{T}"/> is the
/// convenience form that fixes the generator to <see cref="Pcg32"/>.
/// </para>
/// <para>
/// It is deliberately <em>not</em> promised to be byte-identical <em>across</em> platforms, the
/// way <c>Celerity.Ring</c> is. The skip arithmetic runs through <c>Math.Log</c> and
/// <c>Math.Exp</c>, whose last bit .NET does not contractually fix across runtime
/// versions or architectures, and a single ulp either side of a <c>Math.Floor</c>
/// boundary changes the next replacement index and every draw after it. The PRNG itself is
/// exactly portable; the transcendentals on top of it are not, so the guarantee stops where
/// they start.
/// </para>
/// <para>
/// There is deliberately <strong>no <c>Merge</c></strong>. Combining two reservoirs into one
/// that is still uniform over the union requires drawing how many of the <c>k</c> output slots
/// come from each side from a hypergeometric distribution over the two stream lengths — not
/// simply replaying one side's retained items into the other, which over-weights the shorter
/// stream. Rather than ship a subtly biased merge, the sampler ships without one; sample the
/// shards separately, or feed one sampler.
/// </para>
/// <para>
/// The retained sample is exposed as a <see cref="ReadOnlySpan{T}"/> over the sampler's own
/// storage — no copy, no allocation — and the type implements
/// <see cref="IReadOnlyList{T}"/> for the ergonomic path. It holds items in an arbitrary
/// order, not stream order.
/// </para>
/// <para>
/// Not thread-safe.
/// </para>
/// </remarks>
/// <typeparam name="T">The type of the sampled items.</typeparam>
/// <typeparam name="TRng">
/// The random source used to drive the sampling decisions. Must be a value type implementing
/// <see cref="IRandomSource"/> so the JIT can devirtualize and inline it.
/// </typeparam>
public class ReservoirSampler<T, TRng> : IReadOnlyList<T>
    where TRng : struct, IRandomSource
{
    /// <summary>
    /// The next-replacement index used once the drawn skip runs past the end of what a stream
    /// can address: a position no item can occupy, so the reservoir is closed rather than
    /// merely postponed.
    /// </summary>
    /// <remarks>
    /// This is an absolute index rather than a large skip on purpose. Truncating the skip
    /// instead would leave a real index behind it — a long enough stream would arrive there and
    /// take a replacement the algorithm never sampled — and adding a truncated skip to a
    /// position already past the midpoint would wrap the sum negative.
    /// </remarks>
    private const long ClosedIndex = long.MaxValue;

    private readonly T[] _items;
    private TRng _rng;
    private long _seen;
    private long _nextIndex;
    /// <summary>
    /// The logarithm of Algorithm L's acceptance weight, rather than the weight itself.
    /// </summary>
    /// <remarks>
    /// Holding the log is what keeps the sampler from altering its own draws at either end of
    /// the range. The weight is a
    /// running product of <c>U^(1/k)</c> factors, and formed directly it rounds to 1 for every
    /// draw within <c>k · 2^-54</c> of the top — collapsing a range of distinct draws, wider
    /// the larger the reservoir, onto one acceptance decision — and underflows to 0 at the
    /// other end. In log space it is a running <em>sum</em> of strictly negative terms: it
    /// cannot reach either boundary, so no draw has to be clamped and the distribution is left
    /// alone.
    /// </remarks>
    private double _logWeight;
    private int _filled;

    // Bumped by every Add and Clear, so an enumerator can tell the sampler moved under it.
    private int _version;

    // Set while the sampler draws. An Add that the random source makes then would draw for the same place in the
    // stream, and so on without end, so it throws instead.
    private bool _drawing;

    /// <summary>
    /// Initializes a sampler retaining up to <paramref name="capacity"/> items, driven by the
    /// specified random source.
    /// </summary>
    /// <param name="capacity">The maximum number of items to retain. Must be positive.</param>
    /// <param name="rng">The random source, already seeded.</param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="capacity"/> is less than <c>1</c>.
    /// </exception>
    public ReservoirSampler(int capacity, TRng rng)
    {
        if (capacity < 1)
        {
            throw new ArgumentOutOfRangeException(
                nameof(capacity),
                capacity,
                "Reservoir capacity must be at least 1.");
        }

        _items = new T[capacity];
        _rng = rng;
        ResetSkipState();
    }

    /// <summary>Gets the maximum number of items the sampler retains.</summary>
    public int Capacity => _items.Length;

    /// <summary>
    /// Gets the number of items currently retained — <see cref="Capacity"/> once the stream
    /// has been long enough to fill the reservoir, and the number of items seen before that.
    /// </summary>
    public int Count => _filled;

    /// <summary>Gets the total number of items that have passed through the sampler.</summary>
    public long TotalSeen => _seen;

    /// <summary>
    /// Gets a value indicating whether the reservoir is full, i.e. whether at least
    /// <see cref="Capacity"/> items have been seen.
    /// </summary>
    public bool IsFull => _filled == _items.Length;

    /// <summary>
    /// Gets the retained sample as a span over the sampler's own storage. The span is
    /// invalidated by any subsequent <see cref="Add(T)"/> or <see cref="Clear"/>.
    /// </summary>
    public ReadOnlySpan<T> Sample => new(_items, 0, _filled);

    /// <summary>Gets the retained item at the specified position in the sample.</summary>
    /// <param name="index">The position within the retained sample.</param>
    /// <returns>The retained item.</returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="index"/> is negative or not less than <see cref="Count"/>.
    /// </exception>
    public T this[int index]
    {
        get
        {
            if ((uint)index >= (uint)_filled)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(index),
                    index,
                    "Index is outside the retained sample.");
            }

            return _items[index];
        }
    }

    /// <summary>Offers a single item to the sampler.</summary>
    /// <param name="item">The item to offer. It is retained only if the sampling decision keeps it.</param>
    /// <returns>
    /// <c>true</c> if the item was retained (either filling an empty slot or replacing a
    /// previously retained item); otherwise <c>false</c>.
    /// </returns>
    /// <remarks>
    /// If the random source throws, the exception propagates and the sampler is unchanged, as if
    /// the item had not been offered; only the random numbers drawn for it are used up. Offer it
    /// again once the source works: the sampler draws only for items that are about to enter, so
    /// skipping one biases the sample. The generators in <c>Celerity.Primitives</c> never throw.
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    /// The random source changed this sampler, or tried to, while the sampler was drawing from it.
    /// The item has not been offered.
    /// </exception>
    public bool Add(T item)
    {
        long position = _seen;
        if (position == _nextIndex)
        {
            Enter(item, position);
            return true;
        }

        _seen = position + 1;
        _version++;

        if (_filled == _items.Length)
        {
            return false;
        }

        _items[_filled++] = item;
        return true;
    }

    /// <summary>Offers every item in a span to the sampler, in order.</summary>
    /// <param name="items">The items to offer.</param>
    /// <remarks>
    /// <para>
    /// This is the same as calling <see cref="Add(T)"/> once per item, so if the random source
    /// throws, the items before the one it threw on have been offered.
    /// </para>
    /// <para>
    /// There is no <see cref="IEnumerable{T}"/> overload: an overload set holding both a span
    /// and a sequence makes an array argument ambiguous under C# 12, and a sequence is a
    /// one-line <c>foreach</c> over <see cref="Add(T)"/>.
    /// </para>
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    /// The random source changed this sampler, or tried to, while the sampler was drawing from it.
    /// </exception>
    public void Add(ReadOnlySpan<T> items)
    {
        foreach (T item in items)
        {
            Add(item);
        }
    }

    /// <summary>
    /// Discards the retained sample and the stream position, leaving the random source where
    /// it is so a cleared sampler does not replay the same decisions.
    /// </summary>
    public void Clear()
    {
        Array.Clear(_items, 0, _filled);
        _filled = 0;
        _seen = 0;
        _version++;
        ResetSkipState();
    }

    /// <summary>Returns an enumerator over the retained sample.</summary>
    /// <returns>An enumerator over the retained items, in arbitrary order.</returns>
    /// <remarks>
    /// The enumerator fails fast, as the BCL's collections and Celerity's mutable collections do:
    /// after any <see cref="Add(T)"/> or <see cref="Clear"/>, its next
    /// <see cref="IEnumerator.MoveNext"/> throws <see cref="InvalidOperationException"/>. That
    /// includes an <see cref="Add(T)"/> that discards its item, so the failure does not depend on
    /// what the sampling decision happened to be — and it holds after the walk has finished, as
    /// it does for <see cref="List{T}"/>. <see cref="IEnumerator.Reset"/> is supported and
    /// checked the same way.
    /// </remarks>
    public IEnumerator<T> GetEnumerator() => new Enumerator(this);

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    private static void ThrowModified() =>
        throw new InvalidOperationException("Collection was modified; enumeration operation may not execute.");

    private static void ThrowModifiedByRandomSource() =>
        throw new InvalidOperationException("The random source must not change the sampler that is drawing from it.");

    // Hand-written rather than an iterator block: a compiler-generated iterator goes terminal after
    // its first false and never re-enters its body, so it could not report a modification made
    // after the walk ended. The version is captured at GetEnumerator and checked before anything
    // else on every MoveNext and Reset.
    private sealed class Enumerator : IEnumerator<T>
    {
        private readonly ReservoirSampler<T, TRng> _sampler;
        private readonly int _version;
        private int _index;
        private T _current;

        internal Enumerator(ReservoirSampler<T, TRng> sampler)
        {
            _sampler = sampler;
            _version = sampler._version;
            _current = default!;
        }

        public T Current => _current;

        object? IEnumerator.Current => _current;

        public bool MoveNext()
        {
            if (_version != _sampler._version)
            {
                ThrowModified();
            }

            if (_index < _sampler._filled)
            {
                _current = _sampler._items[_index++];
                return true;
            }

            _current = default!;
            return false;
        }

        public void Reset()
        {
            if (_version != _sampler._version)
            {
                ThrowModified();
            }

            _index = 0;
            _current = default!;
        }

        public void Dispose()
        {
        }
    }

    // The skip sequence starts from the item that fills the reservoir, so that one is the first to
    // need a draw.
    private void ResetSkipState()
    {
        _logWeight = 0d;
        _nextIndex = _items.Length - 1;
    }

    /// <summary>
    /// Retains the item at <see cref="_nextIndex"/>, in the last free slot or in place of a random
    /// item, and draws the stream position of the next one.
    /// </summary>
    /// <remarks>
    /// The random source is a caller's code, so it can throw, or change this sampler. Nothing is
    /// written until every draw has been made: a sampler that had moved past
    /// <paramref name="position"/> without a new <see cref="_nextIndex"/> would never accept
    /// another item.
    /// </remarks>
    /// <param name="item">The item to retain.</param>
    /// <param name="position">The item's position in the stream.</param>
    private void Enter(T item, long position)
    {
        int version = _version;
        (int slot, double logWeight, long nextIndex) = Draw(position);
        if (_version != version)
        {
            ThrowModifiedByRandomSource();
        }

        _items[slot] = item;
        _filled = _items.Length;
        _logWeight = logWeight;
        _nextIndex = nextIndex;
        _seen = position + 1;
        _version = version + 1;
    }

    /// <summary>
    /// Makes every draw for the item at <paramref name="position"/>, and changes nothing but the
    /// random source.
    /// </summary>
    /// <param name="position">The position of the item being retained.</param>
    /// <returns>
    /// The slot the item goes to, the log of the acceptance weight that applies after it, and the
    /// position of the next item to retain.
    /// </returns>
    // Never inlined: with the exception region in it, the loop that calls Add would slow down for every item.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private (int Slot, double LogWeight, long NextIndex) Draw(long position)
    {
        if (_drawing)
        {
            ThrowModifiedByRandomSource();
        }

        _drawing = true;
        try
        {
            int slot = _filled < _items.Length ? _filled : _rng.NextInt(_items.Length);

            // The acceptance weight shrinks by a factor U^(1/k). Its log, ln(U) / k, needs no
            // exponential and so cannot round to zero.
            double logWeight = _logWeight + (Math.Log(NextUnitInterval()) / _items.Length);
            return (slot, logWeight, NextIndexAfter(position, logWeight));
        }
        finally
        {
            _drawing = false;
        }
    }

    /// <summary>
    /// Draws the stream position of the next item to retain: <paramref name="position"/> plus one,
    /// plus a geometric skip of <c>floor(ln(U) / ln(1 − w))</c>.
    /// </summary>
    /// <param name="position">The position of the item being retained.</param>
    /// <param name="logWeight">The log of the acceptance weight <c>w</c>.</param>
    /// <returns>
    /// The next position to retain, or <see cref="ClosedIndex"/> when the drawn skip runs past the
    /// end of the stream.
    /// </returns>
    private long NextIndexAfter(long position, double logWeight)
    {
        // log(1 - e^L) computed from the log-weight directly, so neither end of the range
        // has to be approximated by a representable weight. The naive form collapses to zero
        // once the weight drops below the spacing of 1 — and a sampler reading that as a zero
        // acceptance probability would stop accepting while the real one is still positive,
        // which is reachable: the probability tracks k / n, so it passes 2^-54 at around
        // k · 2^54 items, a stream length TotalSeen can still count.
        double denominator = LogOneMinusExp(logWeight);
        double skip = Math.Floor(Math.Log(NextUnitInterval()) / denominator);

        // Close the reservoir only when the skip runs past the last addressable position.
        // Both logs are negative and neither can be zero — the draw is strictly inside (0, 1)
        // and the weight strictly inside (0, 1 - 2^-53] — so the quotient is a positive finite
        // number and this is the only way it can leave long's range. It is also reached well
        // before the weight itself could underflow to zero: the numerator is at least 2^-53 in
        // magnitude, so the quotient outgrows the stream while the weight is still near 1e-35.
        long remaining = ClosedIndex - position - 1;
        return skip >= remaining ? ClosedIndex : position + 1 + (long)skip;
    }

    /// <summary>
    /// <c>log(1 − e^x)</c> for a strictly negative <paramref name="x"/>, accurate at both ends
    /// of its range.
    /// </summary>
    /// <remarks>
    /// Neither single form works throughout. Near zero, <c>e^x</c> is close to 1 and the
    /// subtraction cancels, so the difference has to come from <c>expm1</c>. Far from zero,
    /// <c>1 − e^x</c> is close to 1 and it is the logarithm that loses its bits, so it has to
    /// come from <c>log1p</c>. The split is at <c>e^x = ½</c>, where both are well conditioned.
    /// </remarks>
    /// <param name="x">The log of the weight. Strictly negative.</param>
    /// <returns><c>log(1 − e^x)</c>.</returns>
    private static double LogOneMinusExp(double x)
    {
        const double LogHalf = -0.6931471805599453d;

        if (x > LogHalf)
        {
            return Math.Log(-StableLogMath.ExpM1(x));
        }

        return StableLogMath.Log1P(-Math.Exp(x));
    }

    /// <summary>
    /// Draws a uniform double strictly inside <c>(0, 1)</c>: the 52-bit grid offset by half a
    /// step, so the draws run from <c>2^-53</c> to <c>1 − 2^-53</c>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The offset is what makes the draw unbiased at the ends. <c>NextDouble</c> covers
    /// <c>[0, 1)</c>, and both logarithms here are undefined at zero, so a zero has to become
    /// something — and substituting a subnormal would hand that one outcome in 2^53 a skip
    /// astronomically larger than its neighbours, which is a bias, not a rounding detail.
    /// Shifting the whole grid by half a step gives equiprobable interior points instead, with
    /// no outcome needing special treatment.
    /// </para>
    /// <para>
    /// It is 52 bits rather than 53 so that <em>both</em> endpoints are representable. Half a
    /// step below 1 on the 53-bit grid is a midpoint that rounds to exactly <c>1.0</c>, which
    /// would make that draw's acceptance weight exactly one — and a weight of one never shrinks
    /// again, so the sampler would replace on every later item for the rest of the stream.
    /// </para>
    /// </remarks>
    private double NextUnitInterval() => ((_rng.NextUInt64() >> 12) + 0.5d) * (1.0d / (1UL << 52));
}

/// <summary>
/// A fixed-size uniform random sample of a stream whose length is not known in advance,
/// using <see cref="Pcg32"/> as its random source.
/// </summary>
/// <remarks>
/// Supply a different generator via the <see cref="ReservoirSampler{T, TRng}"/> generic
/// overload — <see cref="Xoshiro256StarStar"/> and <see cref="WyRand"/> are the faster
/// options, <see cref="Pcg32"/> the better-distributed default. See
/// <see cref="ReservoirSampler{T, TRng}"/> for the algorithm and the full contract.
/// </remarks>
/// <typeparam name="T">The type of the sampled items.</typeparam>
public sealed class ReservoirSampler<T> : ReservoirSampler<T, Pcg32>
{
    /// <summary>
    /// Initializes a sampler retaining up to <paramref name="capacity"/> items, seeded from
    /// the specified seed so the sample is reproducible on a given runtime and platform. See
    /// <see cref="ReservoirSampler{T, TRng}"/> for why that stops short of a cross-platform
    /// guarantee.
    /// </summary>
    /// <param name="capacity">The maximum number of items to retain. Must be positive.</param>
    /// <param name="seed">The seed for the underlying <see cref="Pcg32"/> generator.</param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="capacity"/> is less than <c>1</c>.
    /// </exception>
    public ReservoirSampler(int capacity, ulong seed)
        : base(capacity, new Pcg32(seed))
    {
    }
}
