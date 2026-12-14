using Celerity.Collections;

namespace Celerity.Tests.Collections;

/// <summary>
/// A comparer that throws during <c>Remove</c> must leave <see cref="BTreeSet{T, TComparer}"/> and
/// <see cref="BTreeDictionary{TKey, TValue, TComparer}"/> consistent (#716).
///
/// <para>
/// Removing a key held in an internal node pulls its in-order predecessor (or successor) up into the
/// key's slot. The removal used to then delete the original copy by searching for it with the comparer. A
/// comparer that threw during that search left the pulled-up key in two places, the removed key gone, and
/// <c>Count</c> one too high. This happened even with a deterministic comparer that throws for one pair of
/// values only. Separately, a rebalance on the way down was not reported to live enumerators if the comparer
/// threw after it.
/// </para>
///
/// <para>
/// The comparer below throws only when it compares one chosen pair of keys. Each trial builds a three-level
/// tree with many minimal nodes, so the descent rebalances. It picks the pair at or next to the target, so
/// the throw can land at any stage of the removal. It then checks the outcome against the only two acceptable states:
/// the key is still there with nothing else changed, or the key is gone and nothing else changed.
/// </para>
/// </summary>
public class BTreeThrowingComparerTests
{
    private const int Trials = 600;
    private const int Seed = 20261214;

    // Two ways to make the comparer throw: for one unordered pair of keys, or for every comparison of a
    // "poisoned" key against anything except one exempt key.
    private sealed class PairConfig
    {
        public int A = int.MinValue;
        public int B = int.MinValue;
        public int PoisonLow = int.MinValue;
        public int PoisonHigh = int.MinValue;
        public int Exempt = int.MinValue;
        public bool Armed;

        public bool Throws(int x, int y)
        {
            if (!Armed)
                return false;

            if ((x == A && y == B) || (x == B && y == A))
                return true;

            return ((x == PoisonLow || x == PoisonHigh) && y != Exempt)
                || ((y == PoisonLow || y == PoisonHigh) && x != Exempt);
        }
    }

    private readonly struct PairThrowingComparer : IComparer<int>
    {
        private readonly PairConfig _config;

        public PairThrowingComparer(PairConfig config) => _config = config;

        public int Compare(int x, int y)
        {
            if (_config.Throws(x, y))
                throw new InvalidOperationException("unordered pair");

            return x.CompareTo(y);
        }
    }

    // Inserts in a shuffled order and then deletes ~40%, so the tree is three levels deep and full of nodes at
    // the minimum, which is what makes the removal descent rebalance.
    private static List<int> BuildKeys(Random random, out List<int> deleted)
    {
        var keys = Enumerable.Range(0, 3000).Select(i => i * 2).OrderBy(_ => random.Next()).ToList();
        deleted = keys.Where(_ => random.NextDouble() < 0.4).ToList();
        return keys;
    }

    [Fact]
    public void BTreeSet_RemoveWithThrowingComparer_LeavesTheSetConsistent()
    {
        var random = new Random(Seed);
        int threw = 0;

        for (int trial = 0; trial < Trials; trial++)
        {
            var config = new PairConfig();
            var set = new BTreeSet<int, PairThrowingComparer>(new PairThrowingComparer(config));
            List<int> keys = BuildKeys(random, out List<int> deleted);
            foreach (int key in keys)
                set.Add(key);
            foreach (int key in deleted)
                set.Remove(key);

            var oracle = new SortedSet<int>(set);
            int[] present = oracle.ToArray();
            int targetIndex = random.Next(present.Length);
            int target = present[targetIndex];
            ChoosePair(config, random, trial, present, targetIndex);

            // An enumerator parked near the target, inside the nodes a rebalance on the way down would touch, to
            // check that a throw never leaves it walking a stale path.
            var enumerator = set.GetEnumerator();
            int advanced = Math.Max(0, targetIndex + random.Next(-40, 41));
            var seen = new List<int>();
            for (int i = 0; i < advanced && enumerator.MoveNext(); i++)
                seen.Add(enumerator.Current);

            config.Armed = true;
            bool removed;
            try
            {
                removed = set.Remove(target);
                Assert.True(removed);
            }
            catch (InvalidOperationException ex) when (ex.Message == "unordered pair")
            {
                // Once the target is found, Remove compares nothing, so the poisoned neighbours never throw.
                Assert.True(trial % 2 == 0, "Remove compared keys after it had found the target");
                threw++;
                removed = false;
            }

            config.Armed = false;

            if (removed)
                oracle.Remove(target);

            Assert.Equal(oracle.Count, set.Count);
            Assert.Equal(oracle, set);
            AssertEnumeratorIsConsistent(() => enumerator.MoveNext(), () => enumerator.Current, seen, oracle, removed);

            // The tree must keep working normally: finish the removal, then reconcile a few more edits.
            Assert.Equal(oracle.Remove(target), set.Remove(target));
            for (int i = 0; i < 50; i++)
            {
                int key = random.Next(6000);
                if (random.Next(2) == 0)
                    Assert.Equal(oracle.Add(key), set.TryAdd(key));
                else
                    Assert.Equal(oracle.Remove(key), set.Remove(key));
            }

            Assert.Equal(oracle.Count, set.Count);
            Assert.Equal(oracle, set);
        }

        // Half the trials pair the target itself with a nearby key, so a fair share must actually throw. Without
        // that, this test would pass for the wrong reason.
        Assert.True(threw > Trials / 20, $"only {threw} of {Trials} trials threw");
    }

    [Fact]
    public void BTreeDictionary_RemoveWithThrowingComparer_LeavesTheDictionaryConsistent()
    {
        var random = new Random(Seed + 1);
        int threw = 0;

        for (int trial = 0; trial < Trials; trial++)
        {
            var config = new PairConfig();
            var map = new BTreeDictionary<int, int, PairThrowingComparer>(new PairThrowingComparer(config));
            List<int> keys = BuildKeys(random, out List<int> deleted);
            foreach (int key in keys)
                map.Add(key, key * 10);
            foreach (int key in deleted)
                map.Remove(key);

            var oracle = new SortedDictionary<int, int>();
            foreach (KeyValuePair<int, int> pair in map)
                oracle.Add(pair.Key, pair.Value);

            int[] present = oracle.Keys.ToArray();
            int targetIndex = random.Next(present.Length);
            int target = present[targetIndex];
            ChoosePair(config, random, trial, present, targetIndex);

            var enumerator = map.GetEnumerator();
            int advanced = Math.Max(0, targetIndex + random.Next(-40, 41));
            var seen = new List<int>();
            for (int i = 0; i < advanced && enumerator.MoveNext(); i++)
                seen.Add(enumerator.Current.Key);

            config.Armed = true;
            bool removed;
            try
            {
                removed = map.Remove(target, out int value);
                Assert.True(removed);
                Assert.Equal(target * 10, value);
            }
            catch (InvalidOperationException ex) when (ex.Message == "unordered pair")
            {
                // Once the target is found, Remove compares nothing, so the poisoned neighbours never throw.
                Assert.True(trial % 2 == 0, "Remove compared keys after it had found the target");
                threw++;
                removed = false;
            }

            config.Armed = false;

            if (removed)
                oracle.Remove(target);

            AssertSameEntries(oracle, map);
            AssertEnumeratorIsConsistent(
                () => enumerator.MoveNext(), () => enumerator.Current.Key, seen, oracle.Keys, removed);

            Assert.Equal(oracle.Remove(target), map.Remove(target));
            for (int i = 0; i < 50; i++)
            {
                int key = random.Next(6000);
                if (random.Next(2) == 0)
                    Assert.Equal(oracle.TryAdd(key, key * 10), map.TryAdd(key, key * 10));
                else
                    Assert.Equal(oracle.Remove(key), map.Remove(key));
            }

            AssertSameEntries(oracle, map);
        }

        Assert.True(threw > Trials / 20, $"only {threw} of {Trials} trials threw");
    }

    // The one root collapse a search-time rebalance no longer handles: the root holds a single key, both of its
    // children are at the minimum, and that key itself is removed. RemoveFromInternal merges the two children
    // and deletes the separator by position, leaving a zero-key internal root that Remove then drops. Inserting
    // 0..31 splits the first leaf into [0..15] | 16 | [17..31]; removing 0 brings the left child down to the
    // minimum of 15 as well.
    [Fact]
    public void RemovingTheOnlyRootKey_WithMinimalChildren_DropsALevel()
    {
        var set = new BTreeSet<int>();
        var map = new BTreeDictionary<int, int>();
        for (int i = 0; i < 32; i++)
        {
            set.Add(i);
            map.Add(i, i * 10);
        }

        Assert.True(set.Remove(0));
        Assert.True(map.Remove(0));

        Assert.True(set.Remove(16));
        Assert.True(map.Remove(16, out int value));
        Assert.Equal(160, value);

        int[] expected = Enumerable.Range(1, 31).Where(i => i != 16).ToArray();
        Assert.Equal(expected, set);
        Assert.Equal(expected, map.Keys);
        Assert.Equal(expected.Select(i => i * 10), map.Values);

        // The collapsed tree keeps working: grow it back past a split and drain it.
        for (int i = 32; i < 100; i++)
        {
            set.Add(i);
            map.Add(i, i * 10);
        }

        foreach (int key in set.ToArray())
        {
            Assert.True(set.Remove(key));
            Assert.True(map.Remove(key));
        }

        Assert.Empty(set);
        Assert.Empty(map);
    }

    // Even trials pair the target with a nearby key, so the comparer can throw while Remove is still searching
    // for it, possibly after a rebalance on the way down.
    //
    // Odd trials poison the target's in-order neighbours: comparing either one with anything but the target
    // throws. Remove's search only ever compares the target, so it never trips this. But when the target
    // sits in an internal node, the old code pulled a neighbour up into its slot and then searched for that
    // neighbour to delete the original copy. That search threw, and left the neighbour in two places.
    private static void ChoosePair(PairConfig config, Random random, int trial, int[] present, int targetIndex)
    {
        if (trial % 2 == 0)
        {
            config.A = present[targetIndex];
            config.B = present[Math.Clamp(targetIndex + random.Next(-10, 11), 0, present.Length - 1)];
        }
        else
        {
            config.PoisonLow = targetIndex > 0 ? present[targetIndex - 1] : int.MinValue;
            config.PoisonHigh = targetIndex < present.Length - 1 ? present[targetIndex + 1] : int.MinValue;
            config.Exempt = present[targetIndex];
        }
    }

    private static void AssertSameEntries(
        SortedDictionary<int, int> oracle, BTreeDictionary<int, int, PairThrowingComparer> map)
    {
        Assert.Equal(oracle.Count, map.Count);
        Assert.Equal(oracle, map);
        foreach (KeyValuePair<int, int> pair in oracle)
        {
            Assert.True(map.TryGetValue(pair.Key, out int value));
            Assert.Equal(pair.Value, value);
        }
    }

    // A successful removal always invalidates the enumerator. A removal that threw may or may not have
    // rebalanced the tree first: if it did, the enumerator must throw; if it did not, it must carry on and
    // yield exactly the elements still ahead of it.
    private static void AssertEnumeratorIsConsistent(
        Func<bool> moveNext, Func<int> current, List<int> seen, IEnumerable<int> expected, bool removed)
    {
        var rest = new List<int>();
        try
        {
            while (moveNext())
                rest.Add(current());
        }
        catch (InvalidOperationException ex) when (ex.Message != "unordered pair")
        {
            return;
        }

        Assert.False(removed, "a successful Remove must invalidate live enumerators");
        Assert.Equal(expected, seen.Concat(rest));
    }
}
