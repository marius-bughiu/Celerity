using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Celerity.Collections;
using Celerity.Hashing;

namespace Celerity.Tests.Collections;

// Milestone 1.2.0 — issue #18: enumeration surface of CelerityMultiMap.
// Exercises the struct grouping enumerator (one Grouping per distinct key,
// default-key group yielded first), the Keys view, the per-group ValueGroup
// enumerator, mid-enumeration mutation detection (including value-only mutation),
// and the boxed IEnumerable<IGrouping<,>> / non-generic paths via ILookup.
public class CelerityMultiMapEnumerationTests
{
    [Fact]
    public void GetEnumerator_ShouldYieldNothing_WhenEmpty()
    {
        var map = new CelerityMultiMap<int, int, Int32WangNaiveHasher>();

        int count = 0;
        foreach (var g in map)
            count++;

        Assert.Equal(0, count);
    }

    [Fact]
    public void GetEnumerator_ShouldYieldOneGroupingPerKey_WithItsValues()
    {
        var map = new CelerityMultiMap<int, int, Int32WangNaiveHasher>();
        map.Add(1, 10);
        map.Add(1, 11);
        map.Add(2, 20);

        var seen = new Dictionary<int, List<int>>();
        foreach (var g in map)
            seen[g.Key] = g.Values.ToArray().ToList();

        Assert.Equal(2, seen.Count);
        Assert.Equal(new[] { 10, 11 }, seen[1].ToArray());
        Assert.Equal(new[] { 20 }, seen[2].ToArray());
    }

    [Fact]
    public void GetEnumerator_ShouldYieldDefaultKeyGroupFirst()
    {
        var map = new CelerityMultiMap<int, int, Int32WangNaiveHasher>();
        for (int i = 1; i <= 3; i++)
            map.Add(i, i * 10);
        map.Add(0, 100); // zero key out-of-band

        var keysInOrder = new List<int>();
        foreach (var g in map)
            keysInOrder.Add(g.Key);

        Assert.Equal(4, keysInOrder.Count);
        Assert.Equal(0, keysInOrder[0]); // default-key group first
    }

    [Fact]
    public void Grouping_ShouldBeEnumerableOverItsValues()
    {
        var map = new CelerityMultiMap<string, int, StringFnV1AHasher>();
        map.Add("a", 1);
        map.Add("a", 2);
        map.Add("a", 3);

        foreach (var g in map)
        {
            if (g.Key != "a") continue;
            var values = new List<int>();
            foreach (int v in g) // IGrouping<,> is itself IEnumerable<TValue>
                values.Add(v);
            Assert.Equal(new[] { 1, 2, 3 }, values.ToArray());
        }
    }

    [Fact]
    public void Keys_ShouldYieldEveryDistinctKey_IncludingDefault()
    {
        var map = new CelerityMultiMap<int, int, Int32WangNaiveHasher>();
        map.Add(0, 100);
        for (int i = 1; i <= 5; i++)
        {
            map.Add(i, i);
            map.Add(i, i + 1);
        }

        var keys = new List<int>();
        foreach (int key in map.Keys)
            keys.Add(key);

        Assert.Equal(6, map.Keys.Count);
        Assert.Equal(new[] { 0, 1, 2, 3, 4, 5 }, keys.OrderBy(k => k).ToArray());
    }

    [Fact]
    public void NullKey_ShouldBeEnumerated_AsFirstGrouping()
    {
        var map = new CelerityMultiMap<string, int, StringFnV1AHasher>();
        map.Add(null!, 1);
        map.Add("a", 2);
        map.Add("b", 3);

        var keys = new List<string?>();
        foreach (var g in map)
            keys.Add(g.Key);

        Assert.Equal(3, keys.Count);
        Assert.Null(keys[0]); // null/default key group first
        Assert.Contains("a", keys);
        Assert.Contains("b", keys);
    }

    [Fact]
    public void Enumerator_ShouldThrow_WhenKeyAddedDuringEnumeration()
    {
        var map = new CelerityMultiMap<int, int, Int32WangNaiveHasher>();
        for (int i = 1; i <= 3; i++)
            map.Add(i, i * 10);

        var e = map.GetEnumerator();
        Assert.True(e.MoveNext());

        map.Add(99, 990);

        Assert.Throws<InvalidOperationException>(() => e.MoveNext());
    }

    [Fact]
    public void Enumerator_ShouldThrow_WhenValueAddedToExistingKeyDuringEnumeration()
    {
        var map = new CelerityMultiMap<int, int, Int32WangNaiveHasher>();
        map.Add(1, 10);
        map.Add(2, 20);

        var e = map.GetEnumerator();
        Assert.True(e.MoveNext());

        // Adding a value to an existing key is a structural mutation too.
        map.Add(1, 11);

        Assert.Throws<InvalidOperationException>(() => e.MoveNext());
    }

    [Fact]
    public void Enumerator_ShouldThrow_WhenValueRemovedDuringEnumeration()
    {
        var map = new CelerityMultiMap<int, int, Int32WangNaiveHasher>();
        map.Add(1, 10);
        map.Add(1, 11);
        map.Add(2, 20);

        var e = map.GetEnumerator();
        Assert.True(e.MoveNext());

        map.Remove(1, 10);

        Assert.Throws<InvalidOperationException>(() => e.MoveNext());
    }

    [Fact]
    public void BoxedGroupingEnumeration_ShouldYieldEveryKey()
    {
        var map = new CelerityMultiMap<int, int, Int32WangNaiveHasher>();
        for (int i = 1; i <= 3; i++)
            map.Add(i, i * 10);

        IEnumerable<IGrouping<int, int>> boxed = map;

        var keys = new List<int>();
        foreach (IGrouping<int, int> g in boxed)
            keys.Add(g.Key);

        Assert.Equal(3, keys.Count);
        Assert.Equal(new[] { 1, 2, 3 }, keys.OrderBy(k => k).ToArray());
    }

    [Fact]
    public void NonGenericEnumeration_ShouldYieldEveryGrouping()
    {
        var map = new CelerityMultiMap<int, int, Int32WangNaiveHasher>();
        for (int i = 1; i <= 3; i++)
            map.Add(i, i * 10);

        IEnumerable enumerable = map;

        int count = 0;
        foreach (object g in enumerable)
        {
            Assert.IsAssignableFrom<IGrouping<int, int>>(g);
            count++;
        }

        Assert.Equal(3, count);
    }

    [Fact]
    public void ValueGroup_BoxedEnumeration_ShouldYieldValues()
    {
        var map = new CelerityMultiMap<string, int, StringFnV1AHasher>();
        map.Add("a", 1);
        map.Add("a", 2);

        IEnumerable<int> values = map["a"];

        Assert.Equal(new[] { 1, 2 }, values.ToArray());
    }

    [Fact]
    public void Enumerator_ShouldRoundTrip_AfterReset()
    {
        var map = new CelerityMultiMap<int, int, Int32WangNaiveHasher>();
        map.Add(0, 100); // default key exercises the BeforeDefaultKey state
        map.Add(1, 10);
        map.Add(2, 20);

        IEnumerator e = ((IEnumerable)map).GetEnumerator();
        var firstKeys = new List<int>();
        while (e.MoveNext()) firstKeys.Add(((IGrouping<int, int>)e.Current!).Key);
        e.Reset();
        var secondKeys = new List<int>();
        while (e.MoveNext()) secondKeys.Add(((IGrouping<int, int>)e.Current!).Key);

        firstKeys.Sort();
        secondKeys.Sort();
        Assert.Equal(new[] { 0, 1, 2 }, firstKeys);
        Assert.Equal(firstKeys, secondKeys);
    }

    [Fact]
    public void EnumeratorReset_ShouldThrow_WhenMapMutated()
    {
        var map = new CelerityMultiMap<int, int, Int32WangNaiveHasher>();
        map.Add(1, 10);

        var e = map.GetEnumerator();
        e.MoveNext();
        map.Add(2, 20); // bumps the version

        Assert.Throws<InvalidOperationException>(() => e.Reset());
    }

    [Fact]
    public void ValueGroup_ShouldEnumerate_ViaPublicStructEnumerator()
    {
        var map = new CelerityMultiMap<int, int, Int32WangNaiveHasher>();
        map.Add(1, 10);
        map.Add(1, 11);

        // foreach over the ValueGroup struct binds to its public GetEnumerator(),
        // distinct from the boxed IEnumerable<TValue> path tested above.
        int sum = 0;
        foreach (int? v in map[1])
            sum += v ?? 0;

        Assert.Equal(21, sum);
    }

    [Fact]
    public void ValueGroup_ShouldRoundTrip_ThroughNonGenericIEnumerable()
    {
        var map = new CelerityMultiMap<int, int, Int32WangNaiveHasher>();
        map.Add(1, 10);
        map.Add(1, 11);

        var (first, second) = DrainNonGenericTwice<int>(map[1]);

        Assert.Equal(new[] { 10, 11 }, first);
        Assert.Equal(first, second);
    }

    [Fact]
    public void Grouping_ShouldRoundTrip_ThroughNonGenericIEnumerable()
    {
        var map = new CelerityMultiMap<int, int, Int32WangNaiveHasher>();
        map.Add(5, 50);
        map.Add(5, 51);

        foreach (var grouping in map)
        {
            var (first, second) = DrainNonGenericTwice<int>((IEnumerable)grouping);
            Assert.Equal(new[] { 50, 51 }, first);
            Assert.Equal(first, second);
        }
    }

    [Fact]
    public void Keys_ShouldRoundTrip_ThroughNonGenericIEnumerable()
    {
        var map = new CelerityMultiMap<int, int, Int32WangNaiveHasher>();
        map.Add(1, 10);
        map.Add(2, 20);

        var (first, second) = DrainNonGenericTwice<int>(map.Keys);

        first.Sort();
        second.Sort();
        Assert.Equal(new[] { 1, 2 }, first);
        Assert.Equal(first, second);
    }

    // Issue #482: the per-group enumerator walked the backing list by index with no
    // version check, so adding under the key being iterated never terminated,
    // removing silently skipped values, and a group detached by RemoveAll kept
    // yielding. Each of these must now fail fast like the map's own enumerator.

    [Fact]
    public void ValueGroupEnumerator_ShouldThrow_WhenValueAddedUnderSameKey()
    {
        var map = new CelerityMultiMap<int, int, Int32WangNaiveHasher>();
        map.Add(1, 10);
        map.Add(1, 20);

        var e = map[1].GetEnumerator();
        Assert.True(e.MoveNext());
        map.Add(1, 30);

        Assert.Throws<InvalidOperationException>(() => e.MoveNext());
    }

    [Fact]
    public void ValueGroupForeach_ShouldThrow_InsteadOfLoopingForever_WhenAddingUnderSameKey()
    {
        var map = new CelerityMultiMap<int, int, Int32WangNaiveHasher>();
        map.Add(1, 10);

        int iterations = 0;
        Assert.Throws<InvalidOperationException>(() =>
        {
            foreach (int v in map[1])
            {
                // Guard so a regression fails the assertion instead of hanging the run.
                if (++iterations > 100)
                    return;
                map.Add(1, v + 1);
            }
        });
        Assert.Equal(1, iterations);
    }

    [Fact]
    public void ValueGroupEnumerator_ShouldThrow_WhenValueRemovedUnderSameKey()
    {
        var map = new CelerityMultiMap<int, int, Int32WangNaiveHasher>();
        map.Add(1, 10);
        map.Add(1, 20);
        map.Add(1, 30);

        var e = map[1].GetEnumerator();
        Assert.True(e.MoveNext());
        Assert.True(map.Remove(1, 10));

        Assert.Throws<InvalidOperationException>(() => e.MoveNext());
    }

    [Fact]
    public void ValueGroupEnumerator_ShouldThrow_WhenGroupDetachedByRemoveAllAndKeyReAdded()
    {
        var map = new CelerityMultiMap<int, int, Int32WangNaiveHasher>();
        map.Add(1, 10);
        map.Add(1, 20);

        var e = map[1].GetEnumerator();
        Assert.True(e.MoveNext());
        Assert.True(map.RemoveAll(1));
        map.Add(1, 99);

        Assert.Throws<InvalidOperationException>(() => e.MoveNext());
    }

    [Fact]
    public void ValueGroupEnumerator_ShouldThrow_WhenAnotherKeyIsMutated()
    {
        // The contract is map-wide: any mutation, under any key, invalidates it.
        var map = new CelerityMultiMap<int, int, Int32WangNaiveHasher>();
        map.Add(1, 10);
        map.Add(1, 20);

        var e = map[1].GetEnumerator();
        Assert.True(e.MoveNext());
        map.Add(2, 20);

        Assert.Throws<InvalidOperationException>(() => e.MoveNext());
    }

    [Fact]
    public void ValueGroupEnumerator_ShouldThrow_WhenMapCleared()
    {
        var map = new CelerityMultiMap<string, int, StringFnV1AHasher>();
        map.Add(null!, 10); // the out-of-band default-key group
        map.Add(null!, 20);

        var e = map[null!].GetEnumerator();
        Assert.True(e.MoveNext());
        map.Clear();

        Assert.Throws<InvalidOperationException>(() => e.MoveNext());
    }

    [Fact]
    public void ValueGroupEnumerator_ForAbsentKey_ShouldThrow_WhenMapMutated()
    {
        var map = new CelerityMultiMap<int, int, Int32WangNaiveHasher>();

        var e = map[7].GetEnumerator();
        map.Add(7, 70);

        Assert.Throws<InvalidOperationException>(() => e.MoveNext());
    }

    [Fact]
    public void ValueGroupEnumeratorReset_ShouldThrow_WhenMapMutated()
    {
        var map = new CelerityMultiMap<int, int, Int32WangNaiveHasher>();
        map.Add(1, 10);

        var e = map[1].GetEnumerator();
        Assert.True(e.MoveNext());
        map.Add(1, 20);

        Assert.Throws<InvalidOperationException>(() => e.Reset());
    }

    [Fact]
    public void ValueGroupBoxedEnumerator_ShouldThrow_WhenMapMutated()
    {
        var map = new CelerityMultiMap<int, int, Int32WangNaiveHasher>();
        map.Add(1, 10);
        map.Add(1, 20);

        IEnumerator<int> generic = ((IEnumerable<int>)map[1]).GetEnumerator();
        IEnumerator nonGeneric = ((IEnumerable)map[1]).GetEnumerator();
        Assert.True(generic.MoveNext());
        Assert.True(nonGeneric.MoveNext());
        map.Add(1, 30);

        Assert.Throws<InvalidOperationException>(() => generic.MoveNext());
        Assert.Throws<InvalidOperationException>(() => nonGeneric.MoveNext());
    }

    [Fact]
    public void ValueGroupView_ObtainedBeforeMutation_ShouldStillEnumerateLiveGroup()
    {
        // The modification check starts when the view is enumerated, not when it is
        // obtained, so a view held across a mutation still reads the live group.
        var map = new CelerityMultiMap<int, int, Int32WangNaiveHasher>();
        map.Add(1, 10);

        var view = map[1];
        map.Add(1, 20);

        var seen = new List<int>();
        foreach (int v in view)
            seen.Add(v);

        Assert.Equal(new[] { 10, 20 }, seen);
    }

    // Issue #492: a view obtained before RemoveAll / Clear kept the detached backing
    // list, so it went on reporting values the map no longer held — with no exception,
    // because a fresh enumeration captures the current version.
    [Fact]
    public void ValueGroupView_ObtainedBeforeRemoveAll_ShouldBeEmpty()
    {
        var map = new CelerityMultiMap<int, int, Int32WangNaiveHasher>();
        map.Add(1, 10);
        map.Add(1, 20);

        var view = map[1];
        Assert.True(map.RemoveAll(1));

        Assert.Equal(0, view.Count);
        Assert.Empty(view);
        Assert.Throws<ArgumentOutOfRangeException>(() => view[0]);
    }

    [Fact]
    public void ValueGroupView_ObtainedBeforeClear_ShouldBeEmpty()
    {
        var map = new CelerityMultiMap<int, int, Int32WangNaiveHasher>();
        map.Add(1, 10);
        map.Add(2, 20);

        var view = map[1];
        map.Clear();

        Assert.Equal(0, view.Count);
        Assert.Empty(view);
    }

    [Fact]
    public void ValueGroupView_ObtainedBeforeRemoveAll_ShouldSeeValuesReAddedUnderTheKey()
    {
        var map = new CelerityMultiMap<int, int, Int32WangNaiveHasher>();
        map.Add(1, 10);

        var view = map[1];
        map.RemoveAll(1);
        map.Add(1, 30);

        Assert.Equal(1, view.Count);
        Assert.Equal(30, view[0]);
        Assert.Equal(new[] { 30 }, view.ToArray());
    }

    [Fact]
    public void ValueGroupView_WhoseGroupWasEmptiedByRemove_ShouldSeeValuesReAddedUnderTheKey()
    {
        // Remove(key, value) that empties a group drops the key; the next Add makes a new list.
        var map = new CelerityMultiMap<int, int, Int32WangNaiveHasher>();
        map.Add(1, 10);

        var view = map[1];
        Assert.True(map.Remove(1, 10));
        map.Add(1, 40);

        Assert.Equal(new[] { 40 }, view.ToArray());
    }

    [Fact]
    public void ValueGroupView_OfAnAbsentKey_ShouldSeeValuesAddedLater()
    {
        var map = new CelerityMultiMap<int, int, Int32WangNaiveHasher>();

        var view = map[7];
        Assert.False(map.TryGetValues(8, out var tried));
        map.Add(7, 70);
        map.Add(8, 80);

        Assert.Equal(new[] { 70 }, view.ToArray());
        Assert.Equal(new[] { 80 }, tried.ToArray());
    }

    [Fact]
    public void ValueGroupView_OfTheDefaultKey_ShouldFollowRemoveAllAndReAdd()
    {
        // Key 0 lives in the out-of-band default-key group rather than the table.
        var map = new CelerityMultiMap<int, int, Int32WangNaiveHasher>();
        map.Add(0, 1);

        var view = map[0];
        map.RemoveAll(0);
        Assert.Empty(view);

        map.Add(0, 2);
        Assert.Equal(new[] { 2 }, view.ToArray());
    }

    [Fact]
    public void Grouping_HeldAcrossRemoveAll_ShouldReadTheKeysCurrentGroup()
    {
        var map = new CelerityMultiMap<int, int, Int32WangNaiveHasher>();
        map.Add(1, 10);

        var e = map.GetEnumerator();
        Assert.True(e.MoveNext());
        var grouping = e.Current;

        map.RemoveAll(1);
        Assert.Equal(1, grouping.Key);
        Assert.Empty(grouping.Values);
        Assert.Empty(grouping);

        map.Add(1, 50);
        Assert.Equal(new[] { 50 }, grouping.ToArray());
    }

    [Fact]
    public void ValueGroupView_ReadAfterMutation_ShouldStillFailFastOnLaterMutation()
    {
        // Re-resolving the group must not weaken #482: an enumerator taken from a view
        // that was re-resolved still throws on the next modification.
        var map = new CelerityMultiMap<int, int, Int32WangNaiveHasher>();
        map.Add(1, 10);

        var view = map[1];
        map.RemoveAll(1);
        map.Add(1, 20);

        var e = view.GetEnumerator();
        Assert.True(e.MoveNext());
        Assert.Equal(20, e.Current);
        map.Add(1, 30);
        Assert.Throws<InvalidOperationException>(() => e.MoveNext());
    }

    [Fact]
    public void GroupingEnumerator_ShouldThrow_WhenAddingUnderItsKey()
    {
        var map = new CelerityMultiMap<int, int, Int32WangNaiveHasher>();
        map.Add(1, 10);

        int iterations = 0;
        Assert.Throws<InvalidOperationException>(() =>
        {
            foreach (var g in map)
            {
                foreach (int v in g)
                {
                    if (++iterations > 100)
                        return;
                    map.Add(g.Key, v + 1);
                }
            }
        });
        Assert.Equal(1, iterations);
    }

    [Fact]
    public void GroupingBoxedAndValuesEnumerators_ShouldThrow_WhenMapMutated()
    {
        var map = new CelerityMultiMap<int, int, Int32WangNaiveHasher>();
        map.Add(1, 10);

        var outer = map.GetEnumerator();
        Assert.True(outer.MoveNext());
        var grouping = outer.Current;

        IEnumerator<int> generic = ((IEnumerable<int>)grouping).GetEnumerator();
        IEnumerator nonGeneric = ((IEnumerable)grouping).GetEnumerator();
        var values = grouping.Values.GetEnumerator();
        map.Add(1, 20);

        Assert.Throws<InvalidOperationException>(() => generic.MoveNext());
        Assert.Throws<InvalidOperationException>(() => nonGeneric.MoveNext());
        Assert.Throws<InvalidOperationException>(() => values.MoveNext());
    }

    [Fact]
    public void AddRange_FromItsOwnGroup_ShouldThrow_InsteadOfLoopingForever()
    {
        // Review of #482: AddRange bumped the version only after draining its
        // source, so a source enumerating the same group never saw the appends as a
        // modification and kept yielding them.
        var map = new CelerityMultiMap<int, int, Int32WangNaiveHasher>();
        map.Add(1, 10);
        map.Add(1, 20);

        Assert.Throws<InvalidOperationException>(() => map.AddRange(1, map[1]));

        // The one value appended before the throw is committed, and the counts agree.
        Assert.Equal(new[] { 10, 20, 10 }, map[1].ToArray());
        Assert.Equal(3, map.ValueCount);
    }

    [Fact]
    public void AddRange_FromAnEmptyViewOfTheSameMap_ShouldAddNothing_AndNotThrow()
    {
        var map = new CelerityMultiMap<int, int, Int32WangNaiveHasher>();
        map.Add(1, 10);

        map.AddRange(1, map[2]); // key 2 is absent, so the view is empty

        Assert.Equal(new[] { 10 }, map[1].ToArray());
        Assert.False(map.ContainsKey(2));
        Assert.Equal(1, map.ValueCount);
    }

    [Fact]
    public void AddRange_WhenSourceThrowsPartWay_ShouldKeepValueCountConsistent()
    {
        var map = new CelerityMultiMap<int, int, Int32WangNaiveHasher>();
        map.Add(1, 10);

        Assert.Throws<InvalidOperationException>(() => map.AddRange(2, ThrowAfter(2)));

        Assert.Equal(new[] { 0, 1 }, map[2].ToArray());
        Assert.Equal(3, map.ValueCount);
    }

    [Fact]
    public void AddRange_WhenFirstCurrentThrows_ShouldNotRegisterAnEmptyKey()
    {
        var map = new CelerityMultiMap<int, int, Int32WangNaiveHasher>();

        Assert.Throws<InvalidOperationException>(() => map.AddRange(1, new ThrowingCurrentSource()));

        Assert.False(map.ContainsKey(1));
        Assert.Equal(0, map.Count);
        Assert.Equal(0, map.ValueCount);
    }

    public static TheoryData<string, int, bool> SourcesThatChangeTheMap
    {
        get
        {
            var cases = new TheoryData<string, int, bool>();
            foreach (string change in new[] { "RemoveAll", "Remove", "Clear", "RemoveAndAddAgain", "Rename", "AddOthers", "TrimExcess" })
            {
                foreach (int key in new[] { 0, 1 }) // 0 is the default key, which is stored apart
                {
                    cases.Add(change, key, false);
                    cases.Add(change, key, true);
                }
            }

            return cases;
        }
    }

    [Theory]
    [MemberData(nameof(SourcesThatChangeTheMap))]
    public void AddRange_WhenTheSourceChangesTheMap_ShouldMatchOneAddPerValue(string change, int key, bool inCurrent)
    {
        // AddRange looked the key's group up once. A source that removed the key while being read left it
        // appending to a group outside the map: the values were lost, and ValueCount still counted them.
        // The change is made before each of the four values in turn.
        for (int at = 0; at < 4; at++)
        {
            CelerityMultiMap<int, int, Int32WangNaiveHasher> NewMap()
            {
                var map = new CelerityMultiMap<int, int, Int32WangNaiveHasher>(64);
                map.Add(key, 10);
                map.Add(7, 70);
                return map;
            }

            void Change(CelerityMultiMap<int, int, Int32WangNaiveHasher> map)
            {
                switch (change)
                {
                    case "RemoveAll": map.RemoveAll(key); break;
                    case "Remove": while (map.TryGetValues(key, out var group)) map.Remove(key, group.First()); break;
                    case "Clear": map.Clear(); break;
                    case "RemoveAndAddAgain": map.RemoveAll(key); map.Add(key, 99); break;
                    case "Rename": // Count and ValueCount stay the same
                        foreach (int value in map[key].ToArray()) map.Add(200, value);
                        map.RemoveAll(key);
                        break;
                    case "AddOthers": for (int other = 100; other < 300; other++) map.Add(other, other); break;
                    default: map.TrimExcess(); break;
                }
            }

            var expected = NewMap();
            foreach (int value in new ChangingSource(4, at, inCurrent, () => Change(expected)))
                expected.Add(key, value);

            var actual = NewMap();
            actual.AddRange(key, new ChangingSource(4, at, inCurrent, () => Change(actual)));

            Assert.Equal(expected[key].ToArray(), actual[key].ToArray());
            Assert.Equal(expected.Count, actual.Count);
            Assert.Equal(expected.ValueCount, actual.ValueCount);
            Assert.Equal(actual.ValueCount, actual.Sum(group => group.Count()));
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void AddRange_WhenTheSourceRemovesTheKeyBeforeEveryValue_ShouldKeepOnlyTheLastValue(int key)
    {
        var map = new CelerityMultiMap<int, int, Int32WangNaiveHasher>();
        map.AddRange(key, Values());

        Assert.Equal([3], map[key].ToArray());
        Assert.Equal(1, map.Count);
        Assert.Equal(1, map.ValueCount);

        IEnumerable<int> Values()
        {
            for (int value = 0; value < 4; value++)
            {
                map.RemoveAll(key);
                yield return value;
            }
        }
    }

    [Fact]
    public void AddRange_WhenTheSourceReachesTheKeysOwnGroupAfterOtherValues_ShouldThrow()
    {
        var map = new CelerityMultiMap<int, int, Int32WangNaiveHasher>();
        map.Add(1, 10);

        // The group is read from after the first append, so a later one has to stop it. Take ends the test if none does.
        Assert.Throws<InvalidOperationException>(() => map.AddRange(1, new[] { 5 }.Concat(map[1]).Take(100)));

        Assert.Equal([10, 5, 10], map[1].ToArray());
        Assert.Equal(3, map.ValueCount);
    }

    [Fact]
    public void AddRange_WhenLookingTheKeyUpAgainThrows_ShouldKeepTheCountsInStep()
    {
        var key = new FlakyKey();
        var other = new FlakyKey();
        var map = new CelerityMultiMap<FlakyKey, int, DefaultHasher<FlakyKey>>();
        map.Add(key, 10);
        map.Add(other, 20);

        var source = new ChangingSource(2, at: 1, inCurrent: false, () =>
        {
            map.RemoveAll(other);
            key.Throws = true;
        });
        Assert.Throws<NotSupportedException>(() => map.AddRange(key, source));

        key.Throws = false;
        Assert.Equal([10, 0], map[key].ToArray());
        Assert.Equal(1, map.Count);
        Assert.Equal(2, map.ValueCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AddRange_ShouldDisposeTheSourceOnce(bool throws)
    {
        var map = new CelerityMultiMap<int, int, Int32WangNaiveHasher>();
        var source = new ChangingSource(3, at: 1, inCurrent: false, () =>
        {
            if (throws)
                throw new NotSupportedException();
        });

        Assert.Equal(throws, Record.Exception(() => map.AddRange(1, source)) is NotSupportedException);
        Assert.Equal(throws ? 1 : 3, map.ValueCount);
        Assert.Equal(1, source.Disposed);
    }

    private sealed class FlakyKey
    {
        public bool Throws;

        public override int GetHashCode() => Throws ? throw new NotSupportedException() : base.GetHashCode();
    }

    // Yields 0, 1, 2 …, and runs a callback once, from MoveNext or from Current, before one of them.
    private sealed class ChangingSource(int count, int at, bool inCurrent, Action change) : IEnumerable<int>, IEnumerator<int>
    {
        private int _index = -1;

        public int Disposed { get; private set; }

        public int Current
        {
            get
            {
                if (inCurrent && _index == at)
                    change();
                return _index;
            }
        }

        object IEnumerator.Current => Current;

        public bool MoveNext()
        {
            _index++;
            if (!inCurrent && _index == at)
                change();
            return _index < count;
        }

        public void Reset() { }
        public void Dispose() => Disposed++;
        public IEnumerator<int> GetEnumerator() => this;
        IEnumerator IEnumerable.GetEnumerator() => this;
    }

    // One element whose Current getter throws, after MoveNext has returned true.
    private sealed class ThrowingCurrentSource : IEnumerable<int>, IEnumerator<int>
    {
        public int Current => throw new InvalidOperationException("Current failed");
        object IEnumerator.Current => Current;
        public bool MoveNext() => true;
        public void Reset() { }
        public void Dispose() { }
        public IEnumerator<int> GetEnumerator() => this;
        IEnumerator IEnumerable.GetEnumerator() => this;
    }

    private static IEnumerable<int> ThrowAfter(int count)
    {
        for (int i = 0; i < count; i++)
            yield return i;
        throw new InvalidOperationException("source failed");
    }

    [Fact]
    public void DefaultValueGroupAndGrouping_ShouldEnumerateEmpty_WithoutThrowing()
    {
        // default(...) has no owning map, so there is nothing to be modified.
        var group = default(CelerityMultiMap<int, int, Int32WangNaiveHasher>.ValueGroup);
        var e = group.GetEnumerator();
        Assert.False(e.MoveNext());
        e.Reset();
        Assert.False(e.MoveNext());

        var grouping = default(CelerityMultiMap<int, int, Int32WangNaiveHasher>.Grouping);
        Assert.Empty(grouping.Values);
        var ge = grouping.GetEnumerator();
        Assert.False(ge.MoveNext());
    }

    // Drives a struct view through its boxed non-generic IEnumerable/IEnumerator
    // surface (GetEnumerator -> object Current), then Reset()s and drains again.
    private static (List<T> first, List<T> second) DrainNonGenericTwice<T>(IEnumerable view)
    {
        IEnumerator e = view.GetEnumerator();
        var first = new List<T>();
        while (e.MoveNext()) first.Add((T)e.Current!);
        e.Reset();
        var second = new List<T>();
        while (e.MoveNext()) second.Add((T)e.Current!);
        return (first, second);
    }
}
