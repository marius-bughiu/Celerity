using Celerity.Collections;
using Celerity.Hashing;
using CsCheck;

namespace Celerity.Tests.Collections;

/// <summary>
/// Property-based differential coverage for
/// <see cref="IndexedPriorityQueue{TElement, TPriority, THasher}"/> against an independent reference model
/// (a plain <see cref="Dictionary{TKey, TValue}"/> from element to priority). CsCheck generates the
/// starting capacity and the stream of enqueue / enqueue-or-update / update / remove / dequeue operations,
/// with the occasional <c>EnsureCapacity</c>, <c>TrimExcess</c> and <c>Clear</c> between them, and after every
/// operation asserts the two agree on <c>Count</c>, every element's membership and priority, and the current
/// extremum (element + priority). The capacity calls matter because each queued element owns a handle that a
/// removed one gives back for reuse, and <c>TrimExcess</c> renumbers the handles while some may still be free.
/// A final full drain asserts the dequeue sequence is monotonic under the comparer and reproduces exactly the
/// oracle's remaining contents — the strongest guard against a sift-up/sift-down or index-bookkeeping bug that
/// only surfaces after many interleaved heap mutations.
///
/// <para>
/// The same generated script is run against a min-heap and against a max-heap built from an inverted
/// comparer, so a sift that hard-codes a direction rather than consulting the comparer fails on one of the
/// two. The element universe is small relative to the operation count, so elements are frequently already
/// present and the update and reject paths are reached constantly.
/// </para>
/// </summary>
public class IndexedPriorityQueueDifferentialTests
{
    private enum Op { TryEnqueue, EnqueueOrUpdate, Update, Remove, Dequeue, EnsureCapacity, TrimExcess, Clear }

    private const int Universe = 40;

    // The five element operations share 90% of the draws, so the queue still fills; the capacity calls and
    // Clear are rare enough not to keep emptying it. CsCheck shrinks a draw toward 0, a TryEnqueue.
    private static readonly Gen<Op> GenKind = Gen.Int[0, 99].Select(n => n switch
    {
        < 18 => Op.TryEnqueue,
        < 36 => Op.EnqueueOrUpdate,
        < 54 => Op.Update,
        < 72 => Op.Remove,
        < 90 => Op.Dequeue,
        < 95 => Op.EnsureCapacity,
        < 99 => Op.TrimExcess,
        _ => Op.Clear,
    });

    private static readonly Gen<(Op Kind, int Element, int Priority)> GenOp =
        Gen.Select(GenKind, Gen.Int[0, Universe - 1], Gen.Int[0, 999]);

    private static readonly Gen<(int StartCapacity, List<(Op Kind, int Element, int Priority)> Ops)> GenScript =
        Gen.Select(Gen.Int[0, 3], GenOp.List[0, 400]);

    [Fact]
    public void IndexedPriorityQueue_ShouldMatch_AReferenceModel_AsAMinHeap() =>
        Run(Comparer<int>.Default);

    [Fact]
    public void IndexedPriorityQueue_ShouldMatch_AReferenceModel_AsAMaxHeap() =>
        Run(Comparer<int>.Create((a, b) => b.CompareTo(a)));

    private static void Run(IComparer<int> comparer)
    {
        GenScript.Sample(script =>
        {
            var pq = new IndexedPriorityQueue<int, int, Int32WangHasher>(script.StartCapacity, comparer);
            var oracle = new Dictionary<int, int>();

            foreach (var (kind, element, priority) in script.Ops)
            {
                switch (kind)
                {
                    case Op.TryEnqueue:
                        // Skips when already present, matching the throwing overload's contract.
                        if (pq.TryEnqueue(element, priority))
                            oracle[element] = priority;
                        break;

                    case Op.EnqueueOrUpdate:
                        pq.EnqueueOrUpdate(element, priority);
                        oracle[element] = priority;
                        break;

                    case Op.Update:
                        if (oracle.ContainsKey(element))
                        {
                            pq.Update(element, priority);
                            oracle[element] = priority;
                        }
                        else
                        {
                            Assert.False(pq.TryUpdate(element, priority));
                        }

                        break;

                    case Op.Remove:
                    {
                        bool present = oracle.Remove(element, out int expected);
                        Assert.Equal(present, pq.Remove(element, out int actual));
                        if (present)
                            Assert.Equal(expected, actual);
                        break;
                    }

                    case Op.Dequeue:
                        if (oracle.Count == 0)
                        {
                            Assert.False(pq.TryDequeue(out _, out _));
                        }
                        else
                        {
                            Assert.True(pq.TryDequeue(out int e, out int p));
                            AssertIsExtremum(oracle, comparer, e, p);
                            oracle.Remove(e);
                        }

                        break;

                    case Op.EnsureCapacity:
                    {
                        // The element doubles as the headroom asked for, from none to Universe - 1.
                        int wanted = pq.Count + element;
                        Assert.True(pq.EnsureCapacity(wanted) >= wanted);
                        break;
                    }

                    case Op.TrimExcess:
                        pq.TrimExcess();
                        Assert.Equal(pq.Count, pq.Capacity);
                        break;

                    case Op.Clear:
                        pq.Clear();
                        oracle.Clear();
                        break;
                }

                Assert.Equal(oracle.Count, pq.Count);
                AssertPeekMatches(pq, oracle, comparer);
                AssertPrioritiesMatch(pq, oracle);
            }

            // Full drain reconciliation: the sequence must be monotonic under the comparer and empty the
            // queue to exactly the oracle's remaining contents.
            var drained = new Dictionary<int, int>();
            bool first = true;
            int prev = 0;
            while (pq.TryDequeue(out int e, out int p))
            {
                if (!first)
                    Assert.True(comparer.Compare(prev, p) <= 0, "dequeue order not monotonic under the comparer");
                prev = p;
                first = false;
                drained[e] = p;
            }

            Assert.Equal(0, pq.Count);
            Assert.Equal(oracle.Count, drained.Count);
            foreach (KeyValuePair<int, int> kv in oracle)
            {
                Assert.True(drained.TryGetValue(kv.Key, out int dp));
                Assert.Equal(kv.Value, dp);
            }
        }, iter: 40);
    }

    // The peeked element/priority must equal the oracle's current extremum (min for a default comparer, max
    // for the inverted one): the priority is the extreme value, and the element genuinely holds it.
    private static void AssertPeekMatches(
        IndexedPriorityQueue<int, int, Int32WangHasher> pq, Dictionary<int, int> oracle, IComparer<int> comparer)
    {
        if (oracle.Count == 0)
        {
            Assert.False(pq.TryPeek(out _, out _));
            return;
        }

        Assert.True(pq.TryPeek(out int e, out int p));
        AssertIsExtremum(oracle, comparer, e, p);
    }

    // Every element of the universe, present or not, must read back the oracle's priority: a handle that was
    // reused or renumbered wrongly reads another element's slot.
    private static void AssertPrioritiesMatch(
        IndexedPriorityQueue<int, int, Int32WangHasher> pq, Dictionary<int, int> oracle)
    {
        for (int element = 0; element < Universe; element++)
        {
            bool present = oracle.TryGetValue(element, out int expected);
            Assert.Equal(present, pq.TryGetPriority(element, out int actual));
            if (present)
                Assert.Equal(expected, actual);
        }
    }

    private static void AssertIsExtremum(Dictionary<int, int> oracle, IComparer<int> comparer, int element, int priority)
    {
        int extreme = oracle.Values.Aggregate((a, b) => comparer.Compare(a, b) <= 0 ? a : b);
        Assert.Equal(extreme, priority);
        Assert.True(oracle.TryGetValue(element, out int actual));
        Assert.Equal(priority, actual);
    }
}
