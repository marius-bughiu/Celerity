using System.Collections;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Celerity.Primitives;

namespace Celerity.Statistics;

/// <summary>
/// A fixed-size <strong>weighted</strong> random sample, without replacement, of a stream whose
/// length and total weight are not known in advance, parameterized on a custom
/// <see cref="IRandomSource"/> implementation.
/// </summary>
/// <remarks>
/// <para>
/// Each item is offered with a non-negative weight, and the retained sample has exactly the
/// distribution of <c>k</c> successive draws <em>without replacement</em> in which every draw
/// picks a remaining item with probability proportional to its weight. An item twice as heavy is
/// twice as likely to be the first one chosen. The sampler never needs to know the stream's
/// length or its total weight and never stores more than <c>k</c> items, so it samples a stream
/// that does not fit in memory, or one that has no end: log lines weighted by bytes, requests
/// weighted by latency, accounts weighted by spend.
/// </para>
/// <para>
/// Neither .NET nor the rest of this package can do this. <see cref="ReservoirSampler{T, TRng}"/>
/// is uniform only, and <see cref="AliasTable"/> needs every weight before its first draw. The
/// textbook hand-roll is Efraimidis and Spirakis' <strong>A-Res</strong>: give every item the key
/// <c>U^(1/w)</c> and keep the <c>k</c> largest in a <see cref="PriorityQueue{TElement, TPriority}"/>.
/// It is exact, but it draws a random number and takes a logarithm for every item.
/// </para>
/// <para>
/// This type is the same paper's <strong>A-ExpJ</strong>, the exponential-jumps form, which is to
/// A-Res what Li's Algorithm L is to Algorithm R. Once the reservoir is full it draws how much
/// <em>weight</em> must pass before the next item can enter, and every item in between costs one
/// subtraction and one comparison: no random draw, no logarithm, no heap. The sample it keeps has
/// exactly A-Res's distribution. How many items enter, each paying a few transcendentals and a
/// heap step, depends on the weights. When they are comparable it is about <c>k · ln(n / k)</c>,
/// far fewer than <c>n</c>. Skewed weights can move it either way, and a stream whose weights keep
/// growing, so that each item outweighs everything before it, enters nearly every item and pays
/// a per-item cost like A-Res's.
/// </para>
/// <para>
/// <strong>Weights near the ends of the double range</strong>, beyond about <c>1e±290</c>, would put
/// the jump itself outside the double range. While the sample's threshold is there, the sampler
/// draws a key per item, which is A-Res exactly: still correct, at the hand-roll's cost per item.
/// </para>
/// <para>
/// <strong>A weight of zero</strong> is accepted and never retained: the item is counted in
/// <see cref="TotalSeen"/> and changes nothing else. A negative, <c>NaN</c> or infinite weight
/// throws.
/// </para>
/// <para>
/// <strong>Unlike the uniform sampler, this one merges.</strong> A-Res keys are drawn
/// independently per item, so the <c>k</c> smallest keys of two reservoirs together are the
/// <c>k</c> smallest of the two streams together, and <see cref="Merge"/> is exact. Sample
/// shards in parallel and merge the results, giving each shard its <em>own</em> seed: two shards
/// seeded alike draw the same keys in the same order, and their merge is correlated rather than
/// random.
/// </para>
/// <para>
/// Sampling is <strong>seeded</strong>: the same seed and the same stream of items and weights
/// produce the same sample on the same runtime and platform. As with
/// <see cref="ReservoirSampler{T, TRng}"/>, that stops short of a cross-platform promise: the
/// keys and jumps run through <c>Math.Log</c> and <c>Math.Exp</c>, whose last bit .NET does not
/// fix across runtimes or architectures. The decisions are exact in real arithmetic, and in
/// floating point they carry a small relative error: a few ulps for ordinary weights, and about
/// <c>1e-13</c> at the extremes of the double range, where the threshold is rebuilt from a key
/// near 700 through <c>Math.Exp</c>. Either is many orders of magnitude below the sampling noise
/// of the sample itself.
/// </para>
/// <para>
/// The retained sample is exposed as a <see cref="ReadOnlySpan{T}"/> over the sampler's own
/// storage, with no copy and no allocation, and the type implements
/// <see cref="IReadOnlyList{T}"/> for the ergonomic path. Items are held in an arbitrary order,
/// not stream order and not weight order.
/// </para>
/// <para>
/// Not thread-safe.
/// </para>
/// </remarks>
/// <typeparam name="T">The type of the sampled items.</typeparam>
/// <typeparam name="TRng">
/// The random source used to draw the keys and jumps. Must be a value type implementing
/// <see cref="IRandomSource"/> so the JIT can devirtualize and inline it.
/// </typeparam>
public class WeightedReservoirSampler<T, TRng> : IReadOnlyList<T>
    where TRng : struct, IRandomSource
{
    /// <summary><c>ln 2</c>: where <c>1 − e^−a</c> switches from the <c>expm1</c> form to the direct one.</summary>
    private const double Ln2 = 0.6931471805599453d;

    /// <summary>
    /// The largest threshold key, in magnitude, at which the jump is drawn. Inside it the jump
    /// <c>−ln(U) · e^{−key}</c> is a normal double for every draw (between about <c>1.7e-307</c>
    /// and <c>4.5e292</c>), avoiding overflow and subnormal precision loss in the jump. The
    /// countdown remains subject to floating-point rounding. Outside it, which takes weights
    /// beyond about <c>1e±290</c>, the sampler draws a key per item instead.
    /// </summary>
    private const double JumpKeyLimit = 670d;

    private readonly T[] _items;

    /// <summary>
    /// Each retained item's key as the <em>logarithm</em> of an exponential variate,
    /// <c>ln(−ln U) − ln w</c>, kept as a max-heap so the threshold, the largest retained key,
    /// sits at index 0.
    /// </summary>
    /// <remarks>
    /// A-Res's key <c>U^(1/w)</c> and its exponential form <c>−ln(U) / w</c> both leave the double
    /// range at ordinary weights: a weight of <c>10^-310</c> sends the exponential key past
    /// <c>double.MaxValue</c>, and a weight of <c>10^300</c> rounds A-Res's key to exactly 1. The
    /// logarithm of the exponential key is finite for every positive finite weight, subnormals
    /// included, and it orders items the same way: a <em>smaller</em> key is a
    /// stronger claim on a place in the sample.
    /// </remarks>
    private readonly double[] _keys;

    private TRng _rng;
    private long _seen;
    private double _totalWeight;

    /// <summary>
    /// The weight still to pass, once the reservoir is full, before the next item enters it. Each
    /// offered weight is subtracted; the item that takes it to zero or below is the one that
    /// enters.
    /// </summary>
    private double _remaining;

    private int _filled;

    // Bumped by every Add, Merge and Clear, so an enumerator can tell the sampler moved under it.
    private int _version;

    // Set while the sampler draws. An Add or a Merge that the random source makes then could need a draw as well, and
    // so on without end, so it throws instead of drawing.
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
    public WeightedReservoirSampler(int capacity, TRng rng)
    {
        if (capacity < 1)
        {
            throw new ArgumentOutOfRangeException(
                nameof(capacity),
                capacity,
                "Reservoir capacity must be at least 1.");
        }

        _items = new T[capacity];
        _keys = new double[capacity];
        _rng = rng;
    }

    /// <summary>Gets the maximum number of items the sampler retains.</summary>
    public int Capacity => _items.Length;

    /// <summary>
    /// Gets the number of items currently retained: <see cref="Capacity"/> once enough items of
    /// positive weight have been offered to fill the reservoir, and the number of them before that.
    /// </summary>
    public int Count => _filled;

    /// <summary>
    /// Gets the total number of items that have passed through the sampler, zero-weight items
    /// included.
    /// </summary>
    public long TotalSeen => _seen;

    /// <summary>
    /// Gets the sum of every weight offered so far, accumulated in <see cref="double"/>
    /// arithmetic.
    /// </summary>
    /// <remarks>
    /// It is a floating-point running sum: exact for integer weights while it stays below <c>2^53</c>, and subject to
    /// the usual rounding beyond that or for fractional weights. It is <c>+∞</c> once the sum
    /// overflows, which needs weights near <see cref="double.MaxValue"/>; sampling is unaffected.
    /// </remarks>
    public double TotalWeight => _totalWeight;

    /// <summary>
    /// Gets a value indicating whether the reservoir is full, i.e. whether at least
    /// <see cref="Capacity"/> items of positive weight have been seen.
    /// </summary>
    public bool IsFull => _filled == _items.Length;

    /// <summary>
    /// Gets the retained sample as a span over the sampler's own storage. The span is
    /// invalidated by any subsequent <see cref="Add(T, double)"/>, <see cref="Merge"/> or
    /// <see cref="Clear"/>.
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

    /// <summary>Offers a single item to the sampler with the specified weight.</summary>
    /// <param name="item">The item to offer. It is retained only if the sampling decision keeps it.</param>
    /// <param name="weight">
    /// The item's weight: a non-negative finite number. Only the ratios between weights matter,
    /// so they need not sum to anything. A weight of zero is counted and never retained.
    /// </param>
    /// <returns>
    /// <c>true</c> if the item was retained (either filling an empty slot or replacing a
    /// previously retained item); otherwise <c>false</c>.
    /// </returns>
    /// <remarks>
    /// If the random source throws, the exception propagates and the sampler is unchanged, as if
    /// the item had not been offered; only the random numbers drawn for it are used up. Offer it
    /// again once the source works: the sampler draws mostly for items that are about to enter, so
    /// skipping one biases the sample. The generators in <c>Celerity.Primitives</c> never throw.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="weight"/> is negative, <c>NaN</c> or infinite. The sampler is unchanged.
    /// </exception>
    /// <exception cref="OverflowException">
    /// <see cref="TotalSeen"/> is already <see cref="long.MaxValue"/>, which only merges can reach.
    /// The sampler is unchanged.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The random source changed this sampler, or tried to, while the sampler was drawing from it.
    /// The item has not been offered.
    /// </exception>
    public bool Add(T item, double weight)
    {
        // One comparison pair admits exactly the positive finite weights; zero and the invalid
        // ones share the rare path.
        if (!(weight > 0d && weight <= double.MaxValue))
        {
            return AddZeroWeight(weight);
        }

        long seen = checked(_seen + 1);
        bool retained;

        if (_filled == _items.Length)
        {
            double remaining = _remaining - weight;
            if (remaining > 0d)
            {
                _remaining = remaining;
                retained = false;
            }
            else
            {
                // A NaN countdown is the per-item mode: the threshold is outside the jump's range.
                retained = double.IsNaN(remaining) ? Offer(item, weight) : Enter(item, weight);
            }
        }
        else
        {
            Fill(item, weight);
            retained = true;
        }

        // Counted last: when the random source throws, the item has not been offered.
        _seen = seen;
        _version++;
        _totalWeight += weight;
        return retained;
    }

    /// <summary>
    /// Offers every item in a span to the sampler, in order, each with the weight at the same
    /// position in <paramref name="weights"/>.
    /// </summary>
    /// <param name="items">The items to offer.</param>
    /// <param name="weights">The items' weights, one per item. Each must be non-negative and finite.</param>
    /// <remarks>
    /// Every weight is validated before the first item is offered, so a bad weight anywhere in
    /// the batch leaves the sampler exactly as it was. Otherwise this is the same as calling
    /// <see cref="Add(T, double)"/> once per item, so if the random source throws, the items before
    /// the one it threw on have been offered. A span that overlaps the sampler's own storage,
    /// such as its <see cref="Sample"/>, is copied before anything else happens, so the
    /// replacements this call makes cannot rewrite input it has yet to read; that copy is the
    /// only allocation the method makes.
    /// </remarks>
    /// <exception cref="ArgumentException">
    /// <paramref name="weights"/> is not the same length as <paramref name="items"/>, or one of
    /// its weights is negative, <c>NaN</c> or infinite.
    /// </exception>
    /// <exception cref="OverflowException">
    /// The batch would take <see cref="TotalSeen"/> past <see cref="long.MaxValue"/>. Nothing is
    /// offered.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The random source changed this sampler, or tried to, while the sampler was drawing from it.
    /// </exception>
    public void Add(ReadOnlySpan<T> items, ReadOnlySpan<double> weights)
    {
        if (weights.Length != items.Length)
        {
            throw new ArgumentException(
                "There must be exactly one weight per item.",
                nameof(weights));
        }

        // A span over this sampler's own storage (its Sample, or for T = double the same memory
        // passed as weights) would be rewritten by the replacements this call makes, after it was
        // validated. Snapshot it first; this is the only path that allocates.
        if (items.Overlaps(_items))
        {
            items = items.ToArray();
        }

        if (typeof(T) == typeof(double) &&
            weights.Overlaps(MemoryMarshal.CreateReadOnlySpan(
                ref Unsafe.As<T, double>(ref MemoryMarshal.GetArrayDataReference(_items)),
                _items.Length)))
        {
            weights = weights.ToArray();
        }

        // Checked before anything changes, so an overflowing batch is rejected whole.
        long seen = checked(_seen + items.Length);

        foreach (double weight in weights)
        {
            if (!(weight >= 0d && weight <= double.MaxValue))
            {
                throw new ArgumentException(
                    "Every weight must be non-negative and finite.",
                    nameof(weights));
            }
        }

        int i = 0;
        while (i < items.Length && _filled < _items.Length)
        {
            Add(items[i], weights[i]);
            i++;
        }

        if (i == items.Length)
        {
            return;
        }

        // The reservoir is full: run the jump countdown in locals, so the loop is one subtraction,
        // one addition and one well-predicted branch per item, and no item waits for a field to load.
        double remaining = _remaining;
        double total = _totalWeight;

        for (; i < items.Length; i++)
        {
            double weight = weights[i];

            // What the items before this one left, in case the random source throws on it. Storing
            // it costs the loop no time; keeping it in locals would delay both running values.
            _remaining = remaining;
            _totalWeight = total;
            total += weight;
            remaining -= weight;

            // !(remaining > 0) also catches the NaN of per-item mode. A zero weight never enters.
            if (!(remaining > 0d) && weight != 0d)
            {
                AddFromBatch(items[i], weight, before: seen - items.Length + i);

                remaining = _remaining;
                total = _totalWeight;
            }
        }

        _seen = seen;
        _version++;
        _remaining = remaining;
        _totalWeight = total;
    }

    /// <summary>
    /// Offers the item of a batch at which the countdown ends, or any item of it in per-item mode.
    /// </summary>
    /// <param name="item">The item to offer.</param>
    /// <param name="weight">The item's weight. Not zero.</param>
    /// <param name="before">How many items came before this one, over the sampler's whole life.</param>
    // Kept out of the batch loop, where its code would cost every item that is passed over a register move.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private void AddFromBatch(T item, double weight, long before)
    {
        // Counts the items passed over. With none, nothing has changed so far, and a throw from the
        // draw must leave the enumerators valid too.
        if (_seen != before)
        {
            _seen = before;
            _version++;
        }

        Add(item, weight);
    }

    /// <summary>
    /// Folds another sampler's retained sample into this one, so this sampler holds a weighted
    /// sample of both streams together.
    /// </summary>
    /// <param name="other">
    /// The sampler to merge in. It must have the same <see cref="Capacity"/>, and it is left
    /// unchanged.
    /// </param>
    /// <remarks>
    /// <para>
    /// The result is exact: it has the same distribution as one sampler fed both streams. Every
    /// retained item carries the key that decided its place, the keys are independent across
    /// items, and the <c>k</c> smallest keys of the union are the <c>k</c> smallest among the two
    /// sets of <c>k</c> retained ones. <see cref="TotalSeen"/> and <see cref="TotalWeight"/>
    /// become the sums of both, and the next jump is drawn afresh from the merged threshold, which
    /// the exponential jump's memorylessness permits at any point in the stream.
    /// </para>
    /// <para>
    /// Exactness assumes the two samplers' random sources are independent. Give each shard its own
    /// seed: two samplers seeded alike draw the same keys in the same order.
    /// </para>
    /// <para>
    /// If this sampler's random source throws, the exception propagates and neither sampler changes.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="other"/> is <c>null</c>.</exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="other"/> is this sampler, or its capacity differs from this one's.
    /// </exception>
    /// <exception cref="OverflowException">
    /// The two <see cref="TotalSeen"/> counts sum past <see cref="long.MaxValue"/>. This sampler is
    /// unchanged.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The random source changed one of the two samplers during the merge, or tried to. Nothing has
    /// been merged.
    /// </exception>
    public void Merge(WeightedReservoirSampler<T, TRng> other)
    {
        ArgumentNullException.ThrowIfNull(other);

        if (ReferenceEquals(other, this))
        {
            throw new ArgumentException(
                "A sampler cannot be merged with itself: every item would be counted twice.",
                nameof(other));
        }

        if (other._items.Length != _items.Length)
        {
            throw new ArgumentException(
                "Only samplers of the same capacity can be merged.",
                nameof(other));
        }

        // Checked before the heap changes, so an overflowing merge leaves this sampler as it was.
        long seen = checked(_seen + other._seen);

        // The next jump is drawn before that too, because the random source may throw or change
        // either sampler. The draw goes unused if the merged threshold is outside the jump's range.
        double draw = double.NaN;
        if ((long)_filled + other._filled >= _items.Length)
        {
            int version = _version;
            int otherVersion = other._version;
            draw = NextUnitInterval();
            if (_version != version || other._version != otherVersion)
            {
                ThrowModifiedByRandomSource();
            }
        }

        for (int i = 0; i < other._filled; i++)
        {
            double key = other._keys[i];

            if (_filled < _items.Length)
            {
                Push(other._items[i], key);
            }
            else if (key < _keys[0])
            {
                ReplaceRoot(other._items[i], key);
            }
        }

        _seen = seen;
        _totalWeight += other._totalWeight;
        _version++;

        if (_filled == _items.Length)
        {
            _remaining = InJumpRange(_keys[0]) ? Jump(_keys[0], draw) : double.NaN;
        }
    }

    /// <summary>
    /// Discards the retained sample, the stream position and the weight total, leaving the random
    /// source where it is so a cleared sampler does not replay the same decisions.
    /// </summary>
    public void Clear()
    {
        Array.Clear(_items, 0, _filled);
        _filled = 0;
        _seen = 0;
        _totalWeight = 0d;
        _remaining = 0d;
        _version++;
    }

    /// <summary>Returns an enumerator over the retained sample.</summary>
    /// <returns>An enumerator over the retained items, in arbitrary order.</returns>
    /// <remarks>
    /// The enumerator fails fast, as the BCL's collections and Celerity's mutable collections do:
    /// after any <see cref="Add(T, double)"/>, <see cref="Merge"/> or <see cref="Clear"/>, its next
    /// <see cref="IEnumerator.MoveNext"/> throws <see cref="InvalidOperationException"/>. That
    /// includes an <see cref="Add(T, double)"/> that discards its item, so the failure does not
    /// depend on what the sampling decision happened to be, and it holds after the walk has
    /// finished, as it does for <see cref="List{T}"/>. <see cref="IEnumerator.Reset"/> is
    /// supported and checked the same way.
    /// </remarks>
    public IEnumerator<T> GetEnumerator() => new Enumerator(this);

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    private static void ThrowModified() =>
        throw new InvalidOperationException("Collection was modified; enumeration operation may not execute.");

    private static void ThrowModifiedByRandomSource() =>
        throw new InvalidOperationException("The random source must not change the sampler that is drawing from it.");

    /// <summary>
    /// The rare path of <see cref="Add(T, double)"/>: counts a zero weight, or throws for one that
    /// is negative, <c>NaN</c> or infinite.
    /// </summary>
    private bool AddZeroWeight(double weight)
    {
        // -0.0 compares equal to zero and is accepted with it.
        if (weight != 0d)
        {
            throw new ArgumentOutOfRangeException(
                nameof(weight),
                weight,
                "Weight must be non-negative and finite.");
        }

        _seen = checked(_seen + 1);
        _version++;
        return false;
    }

    /// <summary>Retains an item while the reservoir still has room, drawing its key.</summary>
    private void Fill(T item, double weight)
    {
        int version = _version;
        double key = LogExponential(-Math.Log(NextUnitInterval()), weight);

        // The item that fills the reservoir starts the countdown. The threshold is then the larger
        // of its key and the largest one so far.
        double remaining = 0d;
        if (_filled == _items.Length - 1)
        {
            remaining = DrawJump(_filled == 0 || key > _keys[0] ? key : _keys[0]);
        }

        if (_version != version)
        {
            ThrowModifiedByRandomSource();
        }

        Push(item, key);
        _remaining = remaining;
    }

    /// <summary>
    /// Retains the item whose weight completed the jump. Its key is drawn conditioned on beating
    /// the threshold, which is what A-ExpJ's correctness rests on: the jump decided <em>that</em>
    /// this item enters, and the key decides how strongly it holds its place afterwards.
    /// </summary>
    /// <returns><c>true</c>: the item always enters.</returns>
    private bool Enter(T item, double weight)
    {
        int version = _version;

        // The threshold as an exponential variate is E_T = e^{_keys[0]}, and the item's key E is
        // exponential with rate w, conditioned on E < E_T. That is a truncated exponential:
        // E = −ln(1 − p·V) / w for V uniform, with p = 1 − e^{−a}, a = w · E_T, the probability
        // mass below the threshold. Jumps are drawn only while the threshold key is within
        // JumpKeyLimit, so E_T is a normal double here; a product that overflows gives p = 1.
        double a = weight * Math.Exp(_keys[0]);
        double key;

        if (a < Ln2)
        {
            // Small mass: E / E_T = V · q · g, with q = p / a and g = −ln(1 − p·V) / (p·V). Both
            // ratios stay near 1 however small a is, so the key is formed relative to the
            // threshold and nothing underflows. Forming p·V directly would round to zero once a
            // countdown had been run down to a subnormal remainder, and store a key of −∞ that no
            // later item could ever displace.
            double v = NextUnitInterval();
            double q = StableLogMath.OneMinusExpNegativeRatio(a);
            key = _keys[0] + Math.Log(v * q * StableLogMath.Log1PRatio(-(a * q * v)));
        }
        else
        {
            double p = 1d - Math.Exp(-a);
            key = LogExponential(-StableLogMath.Log1P(-p * NextUnitInterval()), weight);
        }

        Replace(item, key, version);
        return true;
    }

    /// <summary>
    /// Evicts the threshold in favour of an item with a smaller key, and draws the next jump.
    /// </summary>
    /// <remarks>
    /// The random source is a caller's code, so it can throw, or change this sampler. The jump is
    /// drawn from the threshold the replacement will leave, before anything is written.
    /// </remarks>
    private void Replace(T item, double key, int version)
    {
        // What ReplaceRoot will leave at the root: the new key, or a child that is larger.
        double threshold = key;
        if (_filled > 1 && _keys[1] > threshold)
        {
            threshold = _keys[1];
        }

        if (_filled > 2 && _keys[2] > threshold)
        {
            threshold = _keys[2];
        }

        double remaining = DrawJump(threshold);
        if (_version != version)
        {
            ThrowModifiedByRandomSource();
        }

        ReplaceRoot(item, key);
        _remaining = remaining;
    }

    /// <summary>
    /// Draws the weight that must pass before the next item enters: exponential with rate equal
    /// to the threshold's exponential key, <c>−ln(U) / E_T</c>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Inside <see cref="JumpKeyLimit"/> the jump is always a positive normal double, so it neither
    /// overflows nor loses its precision as a subnormal.
    /// </para>
    /// <para>
    /// Outside it, no jump is drawn and the countdown becomes <c>NaN</c>, which sends every later
    /// item to <see cref="Offer"/> until a replacement brings the threshold back into range. The
    /// switch depends only on the threshold, never on a draw, so it does not bias the sample: the
    /// jump and the per-item key are two exact ways of deciding the next item, and the exponential
    /// is memoryless between them.
    /// </para>
    /// </remarks>
    private double DrawJump(double threshold) =>
        InJumpRange(threshold) ? Jump(threshold, NextUnitInterval()) : double.NaN;

    private static bool InJumpRange(double threshold) => Math.Abs(threshold) <= JumpKeyLimit;

    private static double Jump(double threshold, double draw) => -Math.Log(draw) * Math.Exp(-threshold);

    /// <summary>
    /// The per-item mode: A-Res itself. The item draws its own key and replaces the threshold if it
    /// beats it. Used only while the threshold is beyond the range in which a jump is a normal
    /// double, which takes weights near the ends of the double range.
    /// </summary>
    private bool Offer(T item, double weight)
    {
        int version = _version;
        double key = LogExponential(-Math.Log(NextUnitInterval()), weight);
        if (_version != version)
        {
            ThrowModifiedByRandomSource();
        }

        if (key >= _keys[0])
        {
            return false;
        }

        Replace(item, key, version);
        return true;
    }

    /// <summary>
    /// The stored key for an exponential variate <c>numerator / weight</c>: its logarithm, taken
    /// from the quotient when that is a normal double and from the difference of logarithms when
    /// the quotient would overflow, underflow or lose precision as a subnormal.
    /// </summary>
    /// <param name="numerator">A positive normal double: <c>−ln U</c>, or its truncated form.</param>
    /// <param name="weight">The item's weight, positive and finite.</param>
    /// <returns><c>ln(numerator) − ln(weight)</c>.</returns>
    private static double LogExponential(double numerator, double weight)
    {
        double exponential = numerator / weight;

        // One logarithm on the common path; the two-logarithm form only at the extremes, where
        // the quotient has left the normal range.
        return double.IsNormal(exponential)
            ? Math.Log(exponential)
            : Math.Log(numerator) - Math.Log(weight);
    }

    /// <summary>Appends a key to the max-heap and sifts it up.</summary>
    private void Push(T item, double key)
    {
        int index = _filled++;

        while (index > 0)
        {
            int parent = (index - 1) >> 1;
            if (_keys[parent] >= key)
            {
                break;
            }

            _keys[index] = _keys[parent];
            _items[index] = _items[parent];
            index = parent;
        }

        _keys[index] = key;
        _items[index] = item;
    }

    /// <summary>
    /// Evicts the threshold, the largest retained key, in favour of a smaller one, and sifts the
    /// newcomer down to its place.
    /// </summary>
    private void ReplaceRoot(T item, double key)
    {
        int count = _filled;
        int index = 0;

        while (true)
        {
            // Unsigned, because 2 · index + 1 passes int.MaxValue once the capacity exceeds 2^30,
            // and a negative child would slip past the bound. index < 2^31, so this cannot wrap.
            uint firstChild = (2u * (uint)index) + 1u;
            if (firstChild >= (uint)count)
            {
                break;
            }

            int child = (int)firstChild;
            int right = child + 1;
            if (right < count && _keys[right] > _keys[child])
            {
                child = right;
            }

            if (_keys[child] <= key)
            {
                break;
            }

            _keys[index] = _keys[child];
            _items[index] = _items[child];
            index = child;
        }

        _keys[index] = key;
        _items[index] = item;
    }

    /// <summary>
    /// Draws a uniform double strictly inside <c>(0, 1)</c>: the 52-bit grid offset by half a
    /// step, so the draws run from <c>2^-53</c> to <c>1 − 2^-53</c> and both logarithms of a
    /// key are finite.
    /// </summary>
    /// <remarks>
    /// The same draw as <see cref="ReservoirSampler{T, TRng}"/>'s, and for the same reason: an
    /// endpoint would make <c>−ln U</c> either zero or infinite, and substituting a neighbour for
    /// that one outcome would bias it.
    /// </remarks>
    // Never inlined: with the exception region in it, the loop that calls Add would slow down for every item.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private double NextUnitInterval()
    {
        if (_drawing)
        {
            ThrowModifiedByRandomSource();
        }

        _drawing = true;
        try
        {
            return ((_rng.NextUInt64() >> 12) + 0.5d) * (1.0d / (1UL << 52));
        }
        finally
        {
            _drawing = false;
        }
    }

    // Hand-written rather than an iterator block: a compiler-generated iterator goes terminal after
    // its first false and never re-enters its body, so it could not report a modification made
    // after the walk ended. The version is captured at GetEnumerator and checked before anything
    // else on every MoveNext and Reset.
    private sealed class Enumerator : IEnumerator<T>
    {
        private readonly WeightedReservoirSampler<T, TRng> _sampler;
        private readonly int _version;
        private int _index;
        private T _current;

        internal Enumerator(WeightedReservoirSampler<T, TRng> sampler)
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
}

/// <summary>
/// A fixed-size weighted random sample, without replacement, of a stream whose length and total
/// weight are not known in advance, using <see cref="Pcg32"/> as its random source.
/// </summary>
/// <remarks>
/// Supply a different generator via the <see cref="WeightedReservoirSampler{T, TRng}"/> generic
/// overload: <see cref="Xoshiro256StarStar"/> and <see cref="WyRand"/> are the faster options,
/// <see cref="Pcg32"/> the better-distributed default. See
/// <see cref="WeightedReservoirSampler{T, TRng}"/> for the algorithm and the full contract.
/// </remarks>
/// <typeparam name="T">The type of the sampled items.</typeparam>
public sealed class WeightedReservoirSampler<T> : WeightedReservoirSampler<T, Pcg32>
{
    /// <summary>
    /// Initializes a sampler retaining up to <paramref name="capacity"/> items, seeded from the
    /// specified seed so the sample is reproducible on a given runtime and platform. See
    /// <see cref="WeightedReservoirSampler{T, TRng}"/> for why that stops short of a
    /// cross-platform guarantee.
    /// </summary>
    /// <param name="capacity">The maximum number of items to retain. Must be positive.</param>
    /// <param name="seed">The seed for the underlying <see cref="Pcg32"/> generator.</param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="capacity"/> is less than <c>1</c>.
    /// </exception>
    public WeightedReservoirSampler(int capacity, ulong seed)
        : base(capacity, new Pcg32(seed))
    {
    }
}
