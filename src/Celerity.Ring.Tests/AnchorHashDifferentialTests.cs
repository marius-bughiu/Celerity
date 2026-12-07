using CsCheck;

namespace Celerity.Ring.Tests;

/// <summary>
/// Differential tests for <see cref="AnchorHash{TNode, TKey, THasher}"/>: after every mutation of a random
/// add / remove sequence, every probe key must route to the node that an independent, textbook AnchorHash
/// (<see cref="AnchorReference"/>) picks, and no key may move except as minimal disruption allows.
/// </summary>
public class AnchorHashDifferentialTests
{
    private static readonly int[] Capacities = { 1, 2, 3, 8, 31, 100 };

    [Fact]
    public void RandomMutationSequences_MatchTheReferenceAnchor()
    {
        uint[] keys = Enumerable.Range(0, 400).Select(i => (uint)i * 2_654_435_761u).ToArray();

        Gen.Select(Gen.Int[0, Capacities.Length - 1], Gen.Int[0, 11].Array[0, 50], Gen.Int[1, 4].Array[50])
            .Sample(t =>
            {
                (int capacityIndex, int[] ops, int[] weights) = t;
                int capacity = Capacities[capacityIndex];
                var anchor = new AnchorHash<string, uint, UInt32Murmur3Hasher>(capacity);
                var reference = new AnchorReference(capacity);
                var model = new Dictionary<string, List<int>>(StringComparer.Ordinal);
                string[]? before = null;

                for (int step = 0; step < ops.Length; step++)
                {
                    // Each op names one of 12 node ids; present nodes are removed, absent ones added.
                    string id = $"node-{ops[step]}";
                    string? left = null, joined = null;
                    if (model.Remove(id, out List<int>? buckets))
                    {
                        Assert.True(anchor.Remove(id));
                        for (int i = buckets.Count - 1; i >= 0; i--)
                            reference.Remove(buckets[i]);
                        left = id;
                    }
                    else
                    {
                        int weight = weights[step % weights.Length];
                        if (weight > reference.FreeBuckets)
                        {
                            Assert.Throws<InvalidOperationException>(() => anchor.Add(id, id, weight));
                            continue;
                        }

                        anchor.Add(id, id, weight);
                        model.Add(id, Enumerable.Range(0, weight).Select(_ => reference.Add()).ToList());
                        joined = id;
                    }

                    Assert.Equal(model.Count, anchor.NodeCount);
                    if (model.Count == 0)
                    {
                        Assert.False(anchor.TryGetNode(0u, out _));
                        before = null;
                        continue;
                    }

                    var owners = new Dictionary<int, string>();
                    foreach (KeyValuePair<string, List<int>> node in model)
                        foreach (int bucket in node.Value)
                            owners.Add(bucket, node.Key);

                    UInt32Murmur3Hasher hasher = default;
                    var after = new string[keys.Length];
                    for (int k = 0; k < keys.Length; k++)
                    {
                        after[k] = anchor.GetNode(keys[k]);
                        Assert.Equal(owners[reference.Route((uint)hasher.Hash(keys[k]))], after[k]);

                        // Minimal disruption: a key moves only off a departing node or onto a joining one.
                        if (before is not null && after[k] != before[k])
                            Assert.True(before[k] == left || after[k] == joined);
                    }

                    before = after;
                }
            }, iter: 300);
    }

    [Fact]
    public void RandomMutationSequences_KeepReplicaSetsDistinctAndOwnerFirst()
    {
        Gen.Select(Gen.Int[0, 11].Array[1, 30], Gen.Int[1, 4].Array[30], Gen.Int[1, 14])
            .Sample(t =>
            {
                (int[] ops, int[] weights, int count) = t;
                var anchor = new StringAnchorHash<string>(capacity: 64);
                for (int step = 0; step < ops.Length; step++)
                {
                    string id = $"node-{ops[step]}";
                    if (!anchor.Remove(id))
                        anchor.Add(id, id, weights[step % weights.Length]);
                }

                var buffer = new string[count];
                for (int i = 0; i < 50; i++)
                {
                    string key = $"key-{i}";
                    IReadOnlyList<string> replicas = anchor.GetReplicas(key, count);
                    Assert.Equal(Math.Min(count, anchor.NodeCount), replicas.Count);
                    Assert.Equal(replicas.Count, replicas.Distinct().Count());
                    if (replicas.Count > 0)
                        Assert.Equal(anchor.GetNode(key), replicas[0]);

                    int written = anchor.GetReplicas(key, buffer);
                    Assert.Equal(replicas, buffer.Take(written));
                }
            }, iter: 200);
    }
}

/// <summary>
/// An independent, textbook AnchorHash: every removed bucket keeps an explicit copy of the working list as it stood
/// right after its removal, and a key on a removed bucket rehashes to a <em>position</em> in that copy. The shipped
/// type replaces the copies with the paper's successor chains, which must find the same bucket. The key mixing is
/// written out here rather than shared, so a change to the shipped routing arithmetic fails against it.
/// </summary>
internal sealed class AnchorReference
{
    private readonly int _capacity;
    private readonly bool[] _removed;
    private readonly List<int>[] _workingAtRemoval;
    private readonly Dictionary<int, int> _positionAtRemoval = new();
    private readonly List<int> _working = new();
    private readonly Stack<int> _stack = new();

    internal AnchorReference(int capacity)
    {
        _capacity = capacity;
        _removed = new bool[capacity];
        _workingAtRemoval = new List<int>[capacity];

        // Every bucket starts removed, as if buckets capacity-1 .. 0 had left one by one from the identity list.
        for (int b = capacity - 1; b >= 0; b--)
        {
            _removed[b] = true;
            _workingAtRemoval[b] = Enumerable.Range(0, b).ToList();
            _stack.Push(b);
        }
    }

    internal int FreeBuckets => _stack.Count;

    // Restores the most recently removed bucket to the list position it left, moving back the bucket that filled it.
    internal int Add()
    {
        int b = _stack.Pop();
        _removed[b] = false;
        if (!_positionAtRemoval.TryGetValue(b, out int position) || position == _working.Count)
        {
            _working.Add(b);
        }
        else
        {
            int filler = _working[position];
            _working[position] = b;
            _working.Add(filler);
        }

        return b;
    }

    // The last working bucket fills b's position, and b keeps a copy of the shrunken list.
    internal void Remove(int b)
    {
        int position = _working.IndexOf(b);
        _positionAtRemoval[b] = position;
        _working[position] = _working[^1];
        _working.RemoveAt(_working.Count - 1);
        _removed[b] = true;
        _workingAtRemoval[b] = new List<int>(_working);
        _stack.Push(b);
    }

    internal int Route(uint keyHash)
    {
        int b = Reduce(Mix(0xFFFF_FFFF, keyHash), _capacity);
        while (_removed[b])
        {
            List<int> list = _workingAtRemoval[b];
            b = list[Reduce(Mix((uint)b, keyHash), list.Count)];
        }

        return b;
    }

    // SplitMix64's finalizer over the (seed, key hash) pair, as the type documents.
    private static ulong Mix(uint seed, uint keyHash)
    {
        ulong z = (((ulong)seed << 32) | keyHash) + 0x9E3779B97F4A7C15UL;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return z ^ (z >> 31);
    }

    private static int Reduce(ulong mix, int range) => (int)(((mix >> 32) * (ulong)range) >> 32);
}
