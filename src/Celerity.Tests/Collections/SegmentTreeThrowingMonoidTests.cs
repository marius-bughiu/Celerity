using System.Reflection;
using System.Runtime.CompilerServices;
using Celerity.Collections;

namespace Celerity.Tests.Collections;

/// <summary>
/// Pins that a monoid which throws partway through an update leaves a <see cref="SegmentTree{T, TMonoid}"/> exactly
/// as it was, whichever combine throws. The fold is string concatenation, so a stale ancestor shows up in the text.
/// </summary>
public class SegmentTreeThrowingMonoidTests
{
    public static TheoryData<int> Lengths => new() { 1, 2, 3, 5, 7, 8, 13, 16, 31, 33 };

    [Theory]
    [MemberData(nameof(Lengths))]
    public void IndexerSet_ShouldLeaveTheTreeUnchanged_WhenAnyCombineThrows(int length) =>
        AssertEveryFailureIsUndone(length, (tree, index) => tree[index] = "X", current => "X");

    [Theory]
    [MemberData(nameof(Lengths))]
    public void Combine_ShouldLeaveTheTreeUnchanged_WhenAnyCombineThrows(int length) =>
        AssertEveryFailureIsUndone(length, (tree, index) => tree.Combine(index, "X"), current => current + "X");

    [Fact]
    public void IndexerSet_ShouldLeaveAValueTypeTreeUnchanged_WhenASumOverflows()
    {
        var tree = new SegmentTree<decimal, SumMonoid<decimal>>(new[] { 1m, 2m, 3m, decimal.MaxValue - 10m });

        // The leaf and its parent fit; only the root overflows, after both have been written.
        Assert.Throws<OverflowException>(() => tree[0] = 100m);

        Assert.Equal(new[] { 1m, 2m, 3m, decimal.MaxValue - 10m }, tree);
        Assert.Equal(3m, tree.Query(0, 2));
        Assert.Equal(decimal.MaxValue - 4m, tree.Aggregate);
    }

    [Fact]
    public void IndexerSet_ShouldLeaveTheTreeUnchanged_WhenACallersFoldOverAPrimitiveOverflows()
    {
        // The library's own monoids cannot throw over a primitive, so their updates are not undone. This one can.
        var tree = new SegmentTree<long, CheckedSum>(new[] { 1L, 2L, 3L, long.MaxValue - 10L });

        Assert.Throws<OverflowException>(() => tree[0] = 100L);

        Assert.Equal(new[] { 1L, 2L, 3L, long.MaxValue - 10L }, tree);
        Assert.Equal(3L, tree.Query(0, 2));
        Assert.Equal(long.MaxValue - 4L, tree.Aggregate);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void ATreeWithoutAncestors_ShouldWorkWithAMonoidThatMayThrow(int length)
    {
        var tree = CreateTree(length, new CallbackState());
        if (length > 0)
            tree[0] = "X";

        Assert.Equal(length > 0 ? "X" : "", tree.Aggregate);
    }

    [Fact]
    public void TheShippedMonoids_ShouldNeedNoUndoBuffer_OverAPrimitive()
    {
        Assert.Empty(Cells(new SegmentTree<int, SumMonoid<int>>(8), "_undo"));
        Assert.Empty(Cells(new SegmentTree<int, MinMonoid<int>>(8), "_undo"));
        Assert.Empty(Cells(new SegmentTree<int, MaxMonoid<int>>(8), "_undo"));
        Assert.Empty(Cells(new SegmentTree<int, BitwiseAndMonoid<int>>(8), "_undo"));
        Assert.Empty(Cells(new SegmentTree<int, BitwiseOrMonoid<int>>(8), "_undo"));
        Assert.Empty(Cells(new SegmentTree<double, SumMonoid<double>>(8), "_undo"));
        Assert.Empty(Cells(new SegmentTree<nuint, SumMonoid<nuint>>(8), "_undo"));
        Assert.Empty(Cells(new SegmentTree<char, MaxMonoid<char>>(8), "_undo"));

        // Any other fold gets one cell for each node from a leaf to the root.
        Assert.Empty(Cells(new SegmentTree<decimal, SumMonoid<decimal>>(0), "_undo"));
        Assert.Equal(4, Cells(new SegmentTree<decimal, SumMonoid<decimal>>(8), "_undo").Length);
        Assert.Equal(4, Cells(new SegmentTree<long, CheckedSum>(8), "_undo").Length);
    }

    [Fact]
    public void AShippedMonoid_ShouldFoldTheLeftChildFirst()
    {
        // A comparison with NaN is false either way round, so of all the shipped folds over primitives only these show
        // which child comes first: Min and Max return their right operand.
        var min = new SegmentTree<double, MinMonoid<double>>(2);
        min[0] = double.NaN;
        min[1] = 1;
        Assert.Equal(1, min.Aggregate);

        var max = new SegmentTree<double, MaxMonoid<double>>(2);
        max[0] = double.NaN;
        max[1] = 1;
        Assert.Equal(1, max.Aggregate);
    }

    [Fact]
    public void FailedUpdate_ShouldKeepTheStackTraceOfTheThrow()
    {
        var callbacks = new CallbackState();
        var tree = CreateTree(4, callbacks);
        callbacks.Arm(2);

        var thrown = Assert.Throws<InjectedException>(() => tree[1] = "X");

        Assert.Contains(nameof(ThrowingConcatMonoid), thrown.StackTrace);
    }

    [Fact]
    public void FailedUpdate_ShouldKeepEnumeratorsValid()
    {
        var callbacks = new CallbackState();
        var tree = CreateTree(4, callbacks);
        var enumerator = tree.GetEnumerator();
        Assert.True(enumerator.MoveNext());

        callbacks.Arm(2);
        Assert.Throws<InjectedException>(() => tree[1] = "X");
        callbacks.Arm(0);

        Assert.True(enumerator.MoveNext());
        Assert.Equal("b", enumerator.Current);

        tree[1] = "X";
        Assert.Throws<InvalidOperationException>(() => enumerator.MoveNext());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Update_ShouldNotRetainOverwrittenReferences(bool fail)
    {
        var callbacks = new CallbackState();
        var tree = CreateTree(8, callbacks);
        if (fail)
        {
            callbacks.Arm(3);
            Assert.Throws<InjectedException>(() => tree[2] = "X");
        }
        else
        {
            tree[2] = "X";
        }

        string?[] undo = Cells(tree, "_undo");
        Assert.NotEmpty(undo);
        Assert.All(undo, Assert.Null);
    }

    [Fact]
    public void Update_ShouldNotRetainOverwrittenReferences_InsideAStruct()
    {
        var tree = new SegmentTree<(string? Name, int Rank), BestRanked>([("a", 1), ("b", 2), ("c", 3), ("d", 4)]);
        tree[2] = ("X", 9);

        (string? Name, int Rank)[] undo = Cells(tree, "_undo");
        Assert.NotEmpty(undo);
        Assert.All(undo, cell => Assert.Equal(default, cell));
    }

    private static void AssertEveryFailureIsUndone(
        int length, Action<SegmentTree<string, ThrowingConcatMonoid>, int> update, Func<string, string> expected)
    {
        for (int index = 0; index < length; index++)
        {
            // Count the combines of a successful update, then fail each of them in turn.
            var callbacks = new CallbackState();
            var reference = CreateTree(length, callbacks);
            callbacks.Arm(0);
            update(reference, index);
            int combines = callbacks.Calls;

            string[] values = Values(length);
            for (int failAt = 1; failAt <= combines; failAt++)
            {
                callbacks = new CallbackState();
                var tree = CreateTree(length, callbacks);

                callbacks.Arm(failAt);
                Assert.Throws<InjectedException>(() => update(tree, index));
                callbacks.Arm(0);
                AssertMatches(values, tree);

                // The same tree still takes the update once the monoid stops throwing.
                update(tree, index);
                string[] updated = Values(length);
                updated[index] = expected(updated[index]);
                AssertMatches(updated, tree);
            }
        }
    }

    // Checks every node, every element and every range. Some nodes only show in the node check: when the length is not
    // a power of two, they span a wrapped range that no query reads, but later updates still combine through them.
    private static void AssertMatches(string[] values, SegmentTree<string, ThrowingConcatMonoid> tree)
    {
        var rebuilt = new SegmentTree<string, ThrowingConcatMonoid>(values, new ThrowingConcatMonoid(new CallbackState()));
        Assert.Equal(Cells(rebuilt, "_tree"), Cells(tree, "_tree"));
        Assert.Equal(values, tree);
        Assert.Equal(string.Concat(values), tree.Aggregate);
        for (int start = 0; start <= values.Length; start++)
        {
            for (int end = start; end <= values.Length; end++)
                Assert.Equal(string.Concat(values[start..end]), tree.Query(start, end));
        }
    }

    private static T[] Cells<T, TMonoid>(SegmentTree<T, TMonoid> tree, string name) where TMonoid : struct, IMonoid<T>
    {
        FieldInfo? field = tree.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.NotNull(field);
        return Assert.IsType<T[]>(field.GetValue(tree));
    }

    private static string[] Values(int length) =>
        Enumerable.Range(0, length).Select(i => ((char)('a' + i)).ToString()).ToArray();

    private static SegmentTree<string, ThrowingConcatMonoid> CreateTree(int length, CallbackState callbacks) =>
        new(Values(length), new ThrowingConcatMonoid(callbacks));

    private sealed class CallbackState
    {
        private int _failAt;

        public int Calls { get; private set; }

        /// <summary>Restarts the count and fails the given call and every later one; 0 never fails.</summary>
        public void Arm(int failAt)
        {
            Calls = 0;
            _failAt = failAt;
        }

        public void OnCall()
        {
            // Every later call fails too, so that undoing a failed update by refolding it would be noticed.
            if (++Calls >= _failAt && _failAt != 0)
                throw new InjectedException();
        }
    }

    private sealed class InjectedException : Exception;

    private readonly struct ThrowingConcatMonoid(CallbackState callbacks) : IMonoid<string>
    {
        public string Identity => string.Empty;

        // Not inlined, so that it is in the stack trace FailedUpdate_ShouldKeepTheStackTraceOfTheThrow looks at.
        [MethodImpl(MethodImplOptions.NoInlining)]
        public string Combine(string left, string right)
        {
            callbacks.OnCall();
            return left + right;
        }
    }

    private readonly struct CheckedSum : IMonoid<long>
    {
        public long Identity => 0;

        public long Combine(long left, long right) => checked(left + right);
    }

    private readonly struct BestRanked : IMonoid<(string? Name, int Rank)>
    {
        public (string? Name, int Rank) Identity => (null, int.MinValue);

        public (string? Name, int Rank) Combine((string? Name, int Rank) left, (string? Name, int Rank) right) =>
            left.Rank >= right.Rank ? left : right;
    }
}
