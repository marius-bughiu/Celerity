namespace Celerity.Ring.Tests;

/// <summary>
/// Behavioural tests for <see cref="AnchorHash{TNode, TKey, THasher}"/>: argument guards, membership, the capacity
/// contract, balance, minimal disruption on removal and addition, the restore-on-re-add property, and routing
/// through both a string and an integer key type.
/// </summary>
public class AnchorHashTests
{
    private static StringAnchorHash<string> AnchorOf(params string[] nodeIds)
    {
        var anchor = new StringAnchorHash<string>();
        foreach (string id in nodeIds)
            anchor.Add(id, id);
        return anchor;
    }

    private static string[] Route(StringAnchorHash<string> anchor, int keys) =>
        Enumerable.Range(0, keys).Select(i => anchor.GetNode($"key-{i}")).ToArray();

    [Fact]
    public void EmptyAnchor_GetNode_Throws()
    {
        var anchor = new StringAnchorHash<string>();
        Assert.Throws<InvalidOperationException>(() => anchor.GetNode("anything"));
    }

    [Fact]
    public void EmptyAnchor_TryGetNode_ReturnsFalse()
    {
        var anchor = new StringAnchorHash<string>();
        Assert.False(anchor.TryGetNode("anything", out string? node));
        Assert.Null(node);
    }

    [Fact]
    public void SingleNode_RoutesEveryKeyToIt()
    {
        var anchor = AnchorOf("only");
        for (int i = 0; i < 1000; i++)
            Assert.Equal("only", anchor.GetNode($"key-{i}"));
    }

    [Fact]
    public void Add_DuplicateNodeId_Throws()
    {
        var anchor = AnchorOf("a");
        Assert.Throws<ArgumentException>(() => anchor.Add("a", "a"));
    }

    [Fact]
    public void Add_NullNodeId_Throws()
    {
        var anchor = new StringAnchorHash<string>();
        Assert.Throws<ArgumentNullException>(() => anchor.Add(null!, "x"));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(int.MinValue)]
    public void Add_WeightBelowOne_Throws(int weight)
    {
        var anchor = new StringAnchorHash<string>();
        Assert.Throws<ArgumentOutOfRangeException>(() => anchor.Add("a", "a", weight));
        Assert.Equal(0, anchor.NodeCount);
    }

    [Fact]
    public void RemoveAndContains_NullNodeId_Throw()
    {
        var anchor = AnchorOf("a");
        Assert.Throws<ArgumentNullException>(() => anchor.Remove(null!));
        Assert.Throws<ArgumentNullException>(() => anchor.Contains(null!));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    [InlineData(AnchorHash<string, string, StringXxHash3Hasher>.MaxCapacity + 1)]
    [InlineData(int.MaxValue)]
    public void Constructor_CapacityOutOfRange_Throws(int capacity)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new StringAnchorHash<string>(capacity));
        Assert.Throws<ArgumentOutOfRangeException>(() => new AnchorHash<string, uint, UInt32IdentityHasher>(capacity));
    }

    [Fact]
    public void DefaultCapacity_Is1024_AndCapacityIsReported()
    {
        Assert.Equal(1_024, new StringAnchorHash<string>().Capacity);
        Assert.Equal(1, new StringAnchorHash<string>(capacity: 1).Capacity);
        Assert.Equal(1 << 22, StringAnchorHash<string>.MaxCapacity);
    }

    [Fact]
    public void Contains_TracksMembership()
    {
        var anchor = AnchorOf("a", "b");
        Assert.True(anchor.Contains("a"));
        Assert.False(anchor.Contains("z"));

        Assert.True(anchor.Remove("a"));
        Assert.False(anchor.Contains("a"));
        Assert.False(anchor.Remove("a"));
        Assert.Equal(1, anchor.NodeCount);
    }

    [Fact]
    public void Add_PastTheCapacity_ThrowsAndChangesNothing()
    {
        var anchor = new StringAnchorHash<string>(capacity: 5);
        anchor.Add("a", "a", weight: 2);
        anchor.Add("b", "b", weight: 2);
        string[] before = Route(anchor, 500);

        Assert.Throws<InvalidOperationException>(() => anchor.Add("c", "c", weight: 2));
        Assert.False(anchor.Contains("c"));
        Assert.Equal(2, anchor.NodeCount);
        Assert.Equal(before, Route(anchor, 500));

        // Exactly filling the capacity is allowed.
        anchor.Add("c", "c", weight: 1);
        Assert.Equal(3, anchor.NodeCount);
    }

    [Fact]
    public void Remove_ReleasesItsWeight_SoTheCapacityCanBeReused()
    {
        var anchor = new StringAnchorHash<string>(capacity: 4);
        anchor.Add("a", "a", weight: 3);
        Assert.Throws<InvalidOperationException>(() => anchor.Add("b", "b", weight: 2));

        anchor.Remove("a");
        anchor.Add("b", "b", weight: 4);
        Assert.All(Route(anchor, 200), owner => Assert.Equal("b", owner));
    }

    [Fact]
    public void CapacityOne_RoutesToItsOnlyNode()
    {
        var anchor = new StringAnchorHash<string>(capacity: 1);
        anchor.Add("solo", "solo");
        Assert.All(Route(anchor, 200), owner => Assert.Equal("solo", owner));

        anchor.Remove("solo");
        anchor.Add("next", "next");
        Assert.All(Route(anchor, 200), owner => Assert.Equal("next", owner));
    }

    [Fact]
    public void Distribution_AcrossEqualNodes_IsTight()
    {
        var anchor = AnchorOf(Enumerable.Range(0, 10).Select(i => $"node-{i}").ToArray());

        const int Keys = 100_000;
        var counts = Route(anchor, Keys).GroupBy(owner => owner).ToDictionary(g => g.Key, g => g.Count());

        // Every working bucket is equally likely, so only key sampling noise remains (σ ≈ 95 keys); ±600 is over
        // 6σ. A ring with 160 virtual nodes needs a ±40% band. The keys are fixed, so the outcome is deterministic.
        Assert.Equal(10, counts.Count);
        foreach (int count in counts.Values)
            Assert.InRange(count, 9_400, 10_600);
    }

    [Fact]
    public void Distribution_StaysTight_AfterChurnAcrossMostOfTheCapacity()
    {
        // 100 nodes in 1,024 buckets, then a third removed: most keys now start on a removed bucket and rehash,
        // some several times. The shares must still be even.
        var anchor = AnchorOf(Enumerable.Range(0, 100).Select(i => $"n{i}").ToArray());
        for (int i = 0; i < 100; i += 3)
            anchor.Remove($"n{i}");

        const int Keys = 200_000;
        var counts = Route(anchor, Keys).GroupBy(owner => owner).ToDictionary(g => g.Key, g => g.Count());

        Assert.Equal(66, counts.Count);
        double mean = Keys / 66.0;   // ≈ 3,030, σ ≈ 55
        foreach (int count in counts.Values)
            Assert.InRange(count, mean - 300, mean + 300);
    }

    [Fact]
    public void Weight_AttractsProportionallyMoreKeys()
    {
        var anchor = new StringAnchorHash<string>();
        anchor.Add("light", "light", weight: 1);
        anchor.Add("heavy", "heavy", weight: 4);

        const int Keys = 100_000;
        int heavy = Route(anchor, Keys).Count(owner => owner == "heavy");

        // 4 of 5 buckets; σ ≈ 0.13% of the keys.
        Assert.InRange(heavy / (double)Keys, 0.79, 0.81);
    }

    [Fact]
    public void RemovingANode_MovesOnlyItsKeys()
    {
        var anchor = AnchorOf(Enumerable.Range(0, 100).Select(i => $"n{i}").ToArray());

        const int Keys = 100_000;
        string[] before = Route(anchor, Keys);
        anchor.Remove("n42");
        string[] after = Route(anchor, Keys);

        int moved = 0;
        for (int i = 0; i < Keys; i++)
        {
            Assert.NotEqual("n42", after[i]);
            if (before[i] == "n42")
                moved++;
            else
                Assert.Equal(before[i], after[i]);
        }

        // The departing node's keys really did spread out rather than pile onto one successor.
        Assert.InRange(moved, 800, 1_200);
        int busiestHeir = Enumerable.Range(0, Keys).Where(i => before[i] == "n42")
            .GroupBy(i => after[i]).Max(g => g.Count());
        Assert.True(busiestHeir < moved / 10, $"{busiestHeir} of {moved} moved keys went to one node");
    }

    [Fact]
    public void AddingANode_MovesKeysOnlyOntoIt()
    {
        var anchor = AnchorOf(Enumerable.Range(0, 20).Select(i => $"n{i}").ToArray());

        const int Keys = 50_000;
        string[] before = Route(anchor, Keys);
        anchor.Add("newcomer", "newcomer", weight: 2);
        string[] after = Route(anchor, Keys);

        int gained = 0;
        for (int i = 0; i < Keys; i++)
        {
            if (after[i] == "newcomer")
                gained++;
            else
                Assert.Equal(before[i], after[i]);
        }

        // 2 of 22 buckets ≈ 9.1%, σ ≈ 0.13%.
        Assert.InRange(gained / (double)Keys, 0.085, 0.097);
    }

    [Fact]
    public void RemoveThenReAdd_RestoresEveryAssignment()
    {
        var anchor = new StringAnchorHash<string>(capacity: 64);
        for (int i = 0; i < 12; i++)
            anchor.Add($"n{i}", $"n{i}", 1 + i % 3);

        const int Keys = 20_000;
        string[] before = Route(anchor, Keys);

        // Last-in, first-out: the re-added nodes take back their own buckets.
        anchor.Remove("n4");
        anchor.Remove("n9");
        anchor.Add("n9", "n9", 1 + 9 % 3);
        anchor.Add("n4", "n4", 1 + 4 % 3);
        Assert.Equal(before, Route(anchor, Keys));
    }

    [Fact]
    public void Remove_LastNode_LeavesTheAnchorEmptyAndUnroutable()
    {
        var anchor = AnchorOf("only");
        Assert.True(anchor.Remove("only"));

        Assert.Equal(0, anchor.NodeCount);
        Assert.False(anchor.TryGetNode("k", out _));
        Assert.Throws<InvalidOperationException>(() => anchor.GetNode("k"));
        Assert.Empty(anchor.GetReplicas("k", 3));
        Assert.Equal(0, anchor.GetReplicas("k", new string[3]));

        anchor.Add("again", "again");
        Assert.Equal("again", anchor.GetNode("k"));
    }

    [Fact]
    public void GetReplicas_ReturnsDistinctNodesOwnerFirst()
    {
        var anchor = AnchorOf("a", "b", "c", "d");

        IReadOnlyList<string> replicas = anchor.GetReplicas("some-key", 3);

        Assert.Equal(3, replicas.Count);
        Assert.Equal(replicas.Count, replicas.Distinct().Count());
        Assert.Equal(anchor.GetNode("some-key"), replicas[0]);
        Assert.Empty(anchor.GetReplicas("k", 0));
        Assert.Equal(0, anchor.GetReplicas("k", Span<string>.Empty));
    }

    [Fact]
    public void GetReplicas_CountExceedingNodes_ReturnsAllDistinctNodes()
    {
        var anchor = AnchorOf("a", "b", "c");
        IReadOnlyList<string> replicas = anchor.GetReplicas("k", 10);
        Assert.Equal(new[] { "a", "b", "c" }, replicas.OrderBy(n => n, StringComparer.Ordinal));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(int.MinValue)]
    public void GetReplicas_NegativeCount_Throws(int count)
    {
        var anchor = AnchorOf("a");
        Assert.Throws<ArgumentOutOfRangeException>(() => anchor.GetReplicas("k", count));
    }

    [Fact]
    public void Backups_SurviveTheRemovalOfANodeOutsideTheReplicaSet()
    {
        // Each salted draw is its own AnchorHash route, so removing a node that is not in a key's replica set
        // leaves that set exactly as it was.
        var anchor = AnchorOf(Enumerable.Range(0, 30).Select(i => $"n{i}").ToArray());
        string[] keys = Enumerable.Range(0, 3_000).Select(i => $"key-{i}").ToArray();
        IReadOnlyList<string>[] before = keys.Select(k => anchor.GetReplicas(k, 3)).ToArray();

        anchor.Remove("n17");

        for (int i = 0; i < keys.Length; i++)
        {
            if (!before[i].Contains("n17"))
                Assert.Equal(before[i], anchor.GetReplicas(keys[i], 3));
        }
    }

    [Fact]
    public void Backups_CanBeReplaced_WhenAReplicaSetMemberLeaves()
    {
        // The documented limit of that guarantee: the draw that named "b" now lands on "d", and the draw that
        // used to be a duplicate now lands on "a", so the surviving backup "c" no longer makes the cut.
        var anchor = new AnchorHash<string, uint, UInt32IdentityHasher>(capacity: 8);
        foreach (string id in new[] { "a", "b", "c", "d", "e", "f" })
            anchor.Add(id, id);

        Assert.Equal(new[] { "e", "b", "c" }, anchor.GetReplicas(55u, 3));
        anchor.Remove("b");
        Assert.Equal(new[] { "e", "d", "a" }, anchor.GetReplicas(55u, 3));
    }

    [Fact]
    public void Works_WithIntegerKeysAndCustomHasher()
    {
        var anchor = new AnchorHash<string, long, Int64WangNaiveHasher>(capacity: 16);
        anchor.Add("shard-a", "shard-a");
        anchor.Add("shard-b", "shard-b");
        anchor.Add("shard-c", "shard-c");

        for (long k = 0; k < 1000; k++)
        {
            string first = anchor.GetNode(k);
            Assert.Contains(first, new[] { "shard-a", "shard-b", "shard-c" });
            Assert.Equal(first, anchor.GetNode(k));
            Assert.True(anchor.TryGetNode(k, out string same));
            Assert.Equal(first, same);
        }
    }
}
