using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Celerity.Primitives;

namespace Celerity.Statistics;

/// <summary>
/// <strong>Weighted random sampling when the weights change between draws</strong>: <c>n</c> non-negative
/// weights, any of which can be reassigned in <c>O(log n)</c>, and a draw that returns outcome <c>i</c> with
/// probability <c>weights[i] / Σ weights</c> in <c>O(log n)</c>.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="AliasTable"/> draws in <c>O(1)</c> but its weights are fixed: changing one means rebuilding it
/// in <c>O(n)</c>. The hand-rolls for a moving distribution are <c>O(n)</c> too: a weight array walked
/// linearly on each draw, or a prefix-sum array patched from the changed index onward and searched with
/// <see cref="Array.BinarySearch{T}(T[], T)"/>. Live load balancing, prioritized experience replay, lottery
/// scheduling and stochastic simulation all reassign weights as often as they draw, so they pay that
/// <c>O(n)</c> on every step. This type is the <strong>sum tree</strong> those workloads hand-write: a complete
/// binary tree whose leaves are the weights and whose internal nodes each hold the sum of their two children,
/// so an update rewrites one root-ward path and a draw walks one leaf-ward path.
/// </para>
/// <para>
/// <strong>No drift.</strong> An update recomputes every node on its path from that node's two children; it
/// never patches a running sum by a delta. The tree is therefore always exactly the fold of its current
/// leaves, the same value it would hold if it were rebuilt from scratch, however many updates came before.
/// A hand-roll that keeps its total by adding <c>newWeight - oldWeight</c> accumulates rounding error with
/// every update and can eventually draw a zero weight or walk off the end of its array. Here a zero weight
/// is <em>guaranteed</em> never to be drawn: the descent never enters a subtree whose sum is zero.
/// </para>
/// <para>
/// <strong>Precision.</strong> A draw scales one 53-bit uniform by <see cref="TotalWeight"/> and descends,
/// comparing it against left-subtree sums. Each sum and each subtraction rounds once, so an outcome's
/// probability is within a few units of double rounding per tree level of <c>weights[i] / Σ weights</c>.
/// Unlike <see cref="AliasTable"/>, which normalizes before summing, the total here is a plain sum and must
/// stay finite: a weight or an update that would push <see cref="TotalWeight"/> past
/// <see cref="double.MaxValue"/> is rejected and leaves the sampler unchanged.
/// </para>
/// <para>
/// <strong>Memory.</strong> The tree is one <see cref="double"/> array of twice the outcome count rounded up
/// to a power of two: between 16 and 32 bytes per outcome. Nothing is allocated after construction.
/// </para>
/// <para>
/// <strong>When not to use it.</strong> If the weights never change, <see cref="AliasTable"/> draws faster:
/// one load against this type's <c>log₂ n</c> dependent loads, which is about what the prefix-sum search
/// costs.
/// </para>
/// <para>
/// <strong>Thread safety.</strong> Not thread-safe for writes. Any number of threads may call
/// <see cref="Sample{TRng}(ref TRng)"/>, <see cref="Select(double)"/> and the indexer's getter at once, as long
/// as no thread is updating a weight and each sampling thread passes its own generator.
/// </para>
/// </remarks>
public sealed class DynamicWeightedSampler
{
    /// <summary>
    /// The largest number of outcomes a sampler can hold: 2^29. The tree is twice the outcome count rounded
    /// up to a power of two, and 2^30 is the largest power of two a <see cref="double"/> array can hold.
    /// </summary>
    public const int MaxCount = 1 << 29;

    // A uniform double in [0, 1) is the top 53 bits of a 64-bit draw times 2^-53.
    private const double UnitScale = 1d / (1UL << 53);

    // The smallest normal double, 2^-1022. At or below it, products land on the subnormal grid of double.Epsilon
    // steps.
    private const double MinNormal = 2.2250738585072014e-308;

    // 2^600, exactly. Multiplying a subnormal by it is exact and lands well inside the normal range, and no node
    // of a tree whose total is subnormal can overflow after it.
    private const double Lift = 4.149515568880993e+180;

    // Node 1 is the root and node k's children are 2k and 2k + 1, so the leaves are the last _leafBase
    // entries, [_leafBase, 2 * _leafBase), and node 0 is unused. Padding leaves past _count stay zero.
    private readonly double[] _tree;
    private readonly int _leafBase;
    private readonly int _count;

    /// <summary>
    /// Creates a sampler over <paramref name="count"/> outcomes, every weight zero. Assign weights through the
    /// indexer before drawing.
    /// </summary>
    /// <param name="count">The number of outcomes, in <c>[1, <see cref="MaxCount"/>]</c>.</param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="count"/> is less than 1 or greater than <see cref="MaxCount"/>.
    /// </exception>
    public DynamicWeightedSampler(int count)
    {
        if (count < 1 || count > MaxCount)
        {
            throw new ArgumentOutOfRangeException(
                nameof(count), count, $"The outcome count must be between 1 and {MaxCount}.");
        }

        _count = count;
        _leafBase = (int)BitOperations.RoundUpToPowerOf2((uint)count);
        _tree = new double[2 * _leafBase];
    }

    /// <summary>
    /// Creates a sampler whose outcome <c>i</c> starts with weight <c>weights[i]</c>, in <c>O(n)</c>.
    /// </summary>
    /// <param name="weights">
    /// The starting weight of each outcome. Only their ratios matter, so they need not sum to 1; every weight
    /// must be finite and non-negative, and they may all be zero. The span is read once and not retained.
    /// </param>
    /// <exception cref="ArgumentException">
    /// <paramref name="weights"/> is empty or longer than <see cref="MaxCount"/>; a weight is negative,
    /// <see cref="double.NaN"/> or infinite; or the weights sum past <see cref="double.MaxValue"/>.
    /// </exception>
    public DynamicWeightedSampler(ReadOnlySpan<double> weights)
    {
        int n = weights.Length;
        if (n == 0)
            throw new ArgumentException("At least one weight is required.", nameof(weights));

        // A span longer than MaxCount needs a 4 GiB buffer, more than any test host has.
        if (n > MaxCount)
            ThrowTooManyWeights(n);

        _count = n;
        _leafBase = (int)BitOperations.RoundUpToPowerOf2((uint)n);
        var tree = new double[2 * _leafBase];
        for (int i = 0; i < n; i++)
        {
            double w = weights[i];
            if (!IsValidWeight(w))
            {
                throw new ArgumentException(
                    $"Every weight must be finite and non-negative; weights[{i}] is {w}.", nameof(weights));
            }

            // + 0d turns -0 into +0, so a stored weight never reads back as negative zero.
            tree[_leafBase + i] = w + 0d;
        }

        for (int node = _leafBase - 1; node >= 1; node--)
            tree[node] = tree[2 * node] + tree[(2 * node) + 1];

        if (double.IsPositiveInfinity(tree[1]))
        {
            throw new ArgumentException(
                "The weights sum past double.MaxValue; scale them down so their total is finite.",
                nameof(weights));
        }

        _tree = tree;
    }

    /// <summary>Gets the number of outcomes.</summary>
    public int Count => _count;

    /// <summary>
    /// Gets the sum of every weight, in <c>O(1)</c>. Always finite. It is the tree's root, so it equals the
    /// pairwise sum of the current weights exactly, however many updates produced them.
    /// </summary>
    public double TotalWeight => _tree[1];

    /// <summary>
    /// Gets the weight of outcome <paramref name="index"/> in <c>O(1)</c>, or reassigns it in
    /// <c>O(log n)</c>. A weight of zero removes the outcome from every draw until it is reassigned.
    /// </summary>
    /// <param name="index">The outcome, in <c>[0, <see cref="Count"/>)</c>.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is outside <c>[0, Count)</c>.</exception>
    /// <exception cref="ArgumentException">
    /// On set: the value is negative, <see cref="double.NaN"/> or infinite, or it would push
    /// <see cref="TotalWeight"/> past <see cref="double.MaxValue"/>. The sampler is unchanged.
    /// </exception>
    public double this[int index]
    {
        get
        {
            if ((uint)index >= (uint)_count)
                ThrowIndexOutOfRange(index);

            return _tree[_leafBase + index];
        }

        set
        {
            if ((uint)index >= (uint)_count)
                ThrowIndexOutOfRange(index);

            if (!IsValidWeight(value))
                ThrowInvalidWeight(value);

            double[] tree = _tree;
            int leaf = _leafBase + index;
            double previous = tree[leaf];
            value += 0d;
            if (value == previous)
                return;

            tree[leaf] = value;
            RecomputePath(tree, leaf);

            if (!double.IsPositiveInfinity(tree[1]))
                return;

            // Recomputing from the children is deterministic, so restoring the leaf restores every node on the
            // path to its exact previous value.
            tree[leaf] = previous;
            RecomputePath(tree, leaf);
            throw new ArgumentException(
                $"Setting weight {index} to {value} would push TotalWeight past double.MaxValue; the sampler is unchanged.",
                nameof(value));
        }
    }

    /// <summary>
    /// Draws one outcome: an index in <c>[0, <see cref="Count"/>)</c>, returned with probability proportional
    /// to its current weight. <c>O(log n)</c>, and it allocates nothing.
    /// </summary>
    /// <typeparam name="TRng">The generator type. A struct, so the JIT devirtualizes and inlines it.</typeparam>
    /// <param name="rng">The generator, advanced in place by exactly one <see cref="IRandomSource.NextUInt64"/>.</param>
    /// <returns>The index of the drawn outcome. Never an outcome whose weight is zero.</returns>
    /// <exception cref="InvalidOperationException">
    /// Every weight is zero. The generator is not advanced.
    /// </exception>
    public int Sample<TRng>(ref TRng rng)
        where TRng : struct, IRandomSource
    {
        double total = _tree[1];
        if (total == 0d)
            ThrowNothingToDraw();

        return Draw(_tree, _leafBase, total, rng.NextUInt64());
    }

    /// <summary>
    /// Fills <paramref name="destination"/> with independent draws, each an index in
    /// <c>[0, <see cref="Count"/>)</c> returned with probability proportional to its current weight. Allocates
    /// nothing.
    /// </summary>
    /// <typeparam name="TRng">The generator type. A struct, so the JIT devirtualizes and inlines it.</typeparam>
    /// <param name="rng">The generator, advanced in place by one <see cref="IRandomSource.NextUInt64"/> per element.</param>
    /// <param name="destination">
    /// The span to fill. An empty span draws nothing and leaves the generator untouched, even when every weight
    /// is zero.
    /// </param>
    /// <exception cref="InvalidOperationException">
    /// <paramref name="destination"/> is not empty and every weight is zero. The generator is not advanced.
    /// </exception>
    public void Sample<TRng>(ref TRng rng, Span<int> destination)
        where TRng : struct, IRandomSource
    {
        if (destination.IsEmpty)
            return;

        double[] tree = _tree;
        double total = tree[1];
        if (total == 0d)
            ThrowNothingToDraw();

        int leafBase = _leafBase;
        for (int i = 0; i < destination.Length; i++)
            destination[i] = Draw(tree, leafBase, total, rng.NextUInt64());
    }

    /// <summary>
    /// Returns the outcome whose slice of <c>[0, <see cref="TotalWeight"/>)</c> contains
    /// <paramref name="position"/>, where the outcomes' slices are laid end to end in index order and each is
    /// as wide as its weight, up to the rounding of the tree's partial sums. <c>O(log n)</c>.
    /// </summary>
    /// <remarks>
    /// This is the descent <see cref="Sample{TRng}(ref TRng)"/> performs, with the position supplied rather
    /// than drawn. It is what <em>stratified</em> sampling needs: prioritized experience replay, for example,
    /// splits the total into <c>k</c> equal segments and selects one uniform position inside each, which spreads
    /// a batch of <c>k</c> draws across the distribution. A zero-weight outcome has an empty slice and is never
    /// returned. The slices end at the tree's rounded partial sums rather than at the exact sums of the weights
    /// before them, so a position within an ulp or two of a boundary can map to the neighbouring outcome, and a
    /// weight too small to change the sum it is added to (<c>2^-53</c> next to a weight of <c>1</c>) can have no
    /// position at all.
    /// </remarks>
    /// <param name="position">A position in <c>[0, <see cref="TotalWeight"/>)</c>.</param>
    /// <returns>The index of the outcome whose slice contains <paramref name="position"/>.</returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="position"/> is negative, <see cref="double.NaN"/>, or not below
    /// <see cref="TotalWeight"/> (so any position, when every weight is zero).
    /// </exception>
    public int Select(double position)
    {
        if (!(position >= 0d && position < _tree[1]))
        {
            throw new ArgumentOutOfRangeException(
                nameof(position), position, "The position must be in [0, TotalWeight).");
        }

        return Descend<Unscaled>(_tree, _leafBase, position);
    }

    /// <summary>
    /// Sets every weight to zero, in <c>O(n)</c>. <see cref="Count"/> is unchanged.
    /// </summary>
    public void Clear() => Array.Clear(_tree);

    // The top 53 bits as a uniform in [0, 1), scaled by the total. Above the smallest normal double the product
    // is below the total: the largest unit value is 1 - 2^-53, which puts total times it at least half an ulp
    // below total, and the spacing below a normal total above 2^-1022 is still at most that ulp. At exactly
    // 2^-1022 the spacing below is subnormal and the product ties back up to the total, so that value takes the
    // lifted path too. The descent stays correct either way; this keeps the distribution exact.
    //
    // A subnormal total would put every target on the subnormal grid, rounding each to a multiple of
    // double.Epsilon and skewing a distribution whose weights are only a few such steps wide. That case descends
    // the same tree with every node read multiplied by an exact power of two, so it is as precise as a normal
    // one. Nothing is copied, and the branch goes the same way on every draw from a given tree.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int Draw(double[] tree, int leafBase, double total, ulong random)
    {
        double unit = (long)(random >> 11) * UnitScale;
        return total > MinNormal
            ? Descend<Unscaled>(tree, leafBase, unit * total)
            : Descend<Lifted>(tree, leafBase, unit * (total * Lift));
    }

    // Finite and non-negative. -0 passes and is stored as +0.
    private static bool IsValidWeight(double weight) => weight >= 0d && !double.IsPositiveInfinity(weight);

    private static void RecomputePath(double[] tree, int leaf)
    {
        ref double t = ref MemoryMarshal.GetArrayDataReference(tree);
        for (nuint node = (nuint)leaf >> 1; node != 0; node >>= 1)
            Unsafe.Add(ref t, node) = Unsafe.Add(ref t, node << 1) + Unsafe.Add(ref t, (node << 1) + 1);
    }

    // Walks from the root to a leaf: left when target falls inside the left child's sum, otherwise right with
    // that sum subtracted. The reads are unchecked because node < leafBase keeps both children below
    // 2 * leafBase, the tree's length.
    //
    // Why a zero weight is unreachable. The walk only ever enters a child whose sum is positive:
    //  - it goes left only when the left sum is positive, and target falls inside it or the right sum is zero;
    //  - otherwise it goes right, which is positive because either the left sum is zero (and the node's sum is
    //    not), or the right sum was tested positive.
    // The root is positive whenever this is called, so by induction the leaf reached has a positive weight. The
    // right-sum test is not redundant: a rounding tie can leave target exactly equal to a node's sum. Weights
    // [3 * 2^-53, 0, 1.5] do it. The root sum 1.5 + 1.5 * 2^-52 ties and rounds up, and the largest target
    // below it, minus the left sum, ties back to exactly 1.5. Without the test, that walk ends on a padding leaf.
    private static int Descend<TScale>(double[] tree, int leafBase, double target)
        where TScale : struct, IScale
    {
        ref double t = ref MemoryMarshal.GetArrayDataReference(tree);
        nuint leaves = (nuint)leafBase;
        nuint node = 1;
        while (node < leaves)
        {
            nuint left = node << 1;
            double leftSum = TScale.Apply(Unsafe.Add(ref t, left));
            if (leftSum > 0d && (target < leftSum || !(TScale.Apply(Unsafe.Add(ref t, left + 1)) > 0d)))
            {
                node = left;
            }
            else
            {
                target -= leftSum;
                node = left + 1;
            }
        }

        return (int)(node - leaves);
    }

    // How a node's stored sum is read during a descent. Struct implementations, so the JIT specializes Descend
    // for each and the identity compiles away.
    private interface IScale
    {
        static abstract double Apply(double value);
    }

    private readonly struct Unscaled : IScale
    {
        public static double Apply(double value) => value;
    }

    private readonly struct Lifted : IScale
    {
        public static double Apply(double value) => value * Lift;
    }

    private static void ThrowTooManyWeights(int count) =>
        throw new ArgumentException(
            $"At most {MaxCount} weights are supported; {count} were given.", "weights");

    private static void ThrowIndexOutOfRange(int index) =>
        throw new ArgumentOutOfRangeException(nameof(index), index, "The index must be in [0, Count).");

    private static void ThrowInvalidWeight(double value) =>
        throw new ArgumentException($"A weight must be finite and non-negative; got {value}.", nameof(value));

    private static void ThrowNothingToDraw() =>
        throw new InvalidOperationException("Every weight is zero, so there is no outcome to draw.");
}
