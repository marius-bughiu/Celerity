using Celerity.Collections;
using Celerity.Hashing;

namespace Celerity.Tests.Collections;

public class ContainsValueTests
{
    // ---------------- IntDictionary ----------------

    [Fact]
    public void IntDictionary_EmptyMap_ReturnsFalse()
    {
        var map = new IntDictionary<int>();
        Assert.False(map.ContainsValue(0));
        Assert.False(map.ContainsValue(42));
    }

    [Fact]
    public void IntDictionary_FindsValueInRegularSlot()
    {
        var map = new IntDictionary<int> { [1] = 100, [2] = 200, [3] = 300 };
        Assert.True(map.ContainsValue(200));
    }

    [Fact]
    public void IntDictionary_ReturnsFalseForMissingValue()
    {
        var map = new IntDictionary<int> { [1] = 100, [2] = 200 };
        Assert.False(map.ContainsValue(999));
    }

    [Fact]
    public void IntDictionary_FindsValueOnlyInZeroKeySlot()
    {
        var map = new IntDictionary<int>();
        map[0] = 777;
        Assert.True(map.ContainsValue(777));
    }

    [Fact]
    public void IntDictionary_DefaultValueLookup_ZeroValue()
    {
        // After insert, value 0 must be reachable via ContainsValue.
        var map = new IntDictionary<int> { [5] = 0, [6] = 1 };
        Assert.True(map.ContainsValue(0));

        // But an empty dictionary must NOT report 0 — the EmptyKey slots
        // are filled with default(TValue) and must be skipped by the scan.
        var empty = new IntDictionary<int>();
        Assert.False(empty.ContainsValue(0));
    }

    [Fact]
    public void IntDictionary_DefaultValueLookup_OnlyZeroKeyHasDefaultValue()
    {
        // Same trap as above but with the value sitting only in the
        // out-of-band zero-key slot.
        var map = new IntDictionary<int>();
        map[0] = 0;
        Assert.True(map.ContainsValue(0));
    }

    [Fact]
    public void IntDictionary_NullValueLookup_ReferenceType()
    {
        var map = new IntDictionary<string?>();
        map[1] = "one";
        map[2] = null;
        Assert.True(map.ContainsValue(null));

        var noNulls = new IntDictionary<string> { [1] = "one", [2] = "two" };
        Assert.False(noNulls.ContainsValue(null));
    }

    [Fact]
    public void IntDictionary_DuplicateValues_ReturnsTrue()
    {
        var map = new IntDictionary<int>
        {
            [1] = 42,
            [2] = 42,
            [3] = 42,
        };
        Assert.True(map.ContainsValue(42));
    }

    [Fact]
    public void IntDictionary_SurvivesResize()
    {
        var map = new IntDictionary<int>(capacity: 4);
        for (int i = 1; i <= 100; i++)
            map[i] = i * 10;

        Assert.True(map.ContainsValue(770));
        Assert.False(map.ContainsValue(-1));
    }

    [Fact]
    public void IntDictionary_AfterRemove_ReturnsFalse()
    {
        var map = new IntDictionary<int> { [1] = 100, [2] = 200 };
        map.Remove(1);
        Assert.False(map.ContainsValue(100));
        Assert.True(map.ContainsValue(200));
    }

    [Fact]
    public void IntDictionary_AfterZeroKeyRemove_ReturnsFalse()
    {
        var map = new IntDictionary<int>();
        map[0] = 555;
        map[1] = 100;
        map.Remove(0);
        Assert.False(map.ContainsValue(555));
        Assert.True(map.ContainsValue(100));
    }

    // ---------------- LongDictionary ----------------

    [Fact]
    public void LongDictionary_EmptyMap_ReturnsFalse()
    {
        var map = new LongDictionary<int>();
        Assert.False(map.ContainsValue(0));
        Assert.False(map.ContainsValue(42));
    }

    [Fact]
    public void LongDictionary_FindsValueInRegularSlot()
    {
        var map = new LongDictionary<int> { [1L] = 100, [2L] = 200, [3L] = 300 };
        Assert.True(map.ContainsValue(200));
    }

    [Fact]
    public void LongDictionary_ReturnsFalseForMissingValue()
    {
        var map = new LongDictionary<int> { [1L] = 100, [2L] = 200 };
        Assert.False(map.ContainsValue(999));
    }

    [Fact]
    public void LongDictionary_FindsValueOnlyInZeroKeySlot()
    {
        var map = new LongDictionary<int>();
        map[0L] = 777;
        Assert.True(map.ContainsValue(777));
    }

    [Fact]
    public void LongDictionary_DefaultValueLookup_ZeroValue()
    {
        var empty = new LongDictionary<int>();
        Assert.False(empty.ContainsValue(0));

        var map = new LongDictionary<int> { [5L] = 0, [6L] = 1 };
        Assert.True(map.ContainsValue(0));
    }

    [Fact]
    public void LongDictionary_NullValueLookup_ReferenceType()
    {
        var map = new LongDictionary<string?>();
        map[1L] = "one";
        map[2L] = null;
        Assert.True(map.ContainsValue(null));
    }

    [Fact]
    public void LongDictionary_SurvivesResize()
    {
        var map = new LongDictionary<int>(capacity: 4);
        for (long i = 1; i <= 100; i++)
            map[i] = (int)(i * 10);

        Assert.True(map.ContainsValue(770));
        Assert.False(map.ContainsValue(-1));
    }

    // ---------------- CelerityDictionary ----------------

    [Fact]
    public void CelerityDictionary_EmptyMap_ReturnsFalse()
    {
        var map = new CelerityDictionary<int, int, Int32WangNaiveHasher>();
        Assert.False(map.ContainsValue(0));
        Assert.False(map.ContainsValue(42));
    }

    [Fact]
    public void CelerityDictionary_FindsValueInRegularSlot()
    {
        var map = new CelerityDictionary<int, int, Int32WangNaiveHasher> { [1] = 100, [2] = 200, [3] = 300 };
        Assert.True(map.ContainsValue(200));
    }

    [Fact]
    public void CelerityDictionary_ReturnsFalseForMissingValue()
    {
        var map = new CelerityDictionary<int, int, Int32WangNaiveHasher> { [1] = 100, [2] = 200 };
        Assert.False(map.ContainsValue(999));
    }

    [Fact]
    public void CelerityDictionary_FindsValueOnlyInDefaultKeySlot_IntKey()
    {
        var map = new CelerityDictionary<int, int, Int32WangNaiveHasher>();
        map[0] = 777;
        Assert.True(map.ContainsValue(777));
    }

    [Fact]
    public void CelerityDictionary_FindsValueOnlyInDefaultKeySlot_NullStringKey()
    {
        var map = new CelerityDictionary<string, int, StringFnV1AHasher>();
        map[null!] = 777;
        Assert.True(map.ContainsValue(777));
    }

    [Fact]
    public void CelerityDictionary_DefaultValueLookup_ZeroValue()
    {
        // EmptyKey slots in the probe array are populated with default(TKey)
        // and default(TValue). ContainsValue must skip those.
        var empty = new CelerityDictionary<int, int, Int32WangNaiveHasher>();
        Assert.False(empty.ContainsValue(0));

        var map = new CelerityDictionary<int, int, Int32WangNaiveHasher> { [5] = 0, [6] = 1 };
        Assert.True(map.ContainsValue(0));
    }

    [Fact]
    public void CelerityDictionary_NullValueLookup_ReferenceType()
    {
        var map = new CelerityDictionary<int, string?, Int32WangNaiveHasher>();
        map[1] = "one";
        map[2] = null;
        Assert.True(map.ContainsValue(null));

        var noNulls = new CelerityDictionary<int, string, Int32WangNaiveHasher> { [1] = "one", [2] = "two" };
        Assert.False(noNulls.ContainsValue(null));
    }

    [Fact]
    public void CelerityDictionary_DuplicateValues_ReturnsTrue()
    {
        var map = new CelerityDictionary<int, int, Int32WangNaiveHasher>
        {
            [1] = 42,
            [2] = 42,
            [3] = 42,
        };
        Assert.True(map.ContainsValue(42));
    }

    [Fact]
    public void CelerityDictionary_SurvivesResize()
    {
        var map = new CelerityDictionary<int, int, Int32WangNaiveHasher>(capacity: 4);
        for (int i = 1; i <= 100; i++)
            map[i] = i * 10;

        Assert.True(map.ContainsValue(770));
        Assert.False(map.ContainsValue(-1));
    }

    [Fact]
    public void CelerityDictionary_AfterDefaultKeyRemove_ReturnsFalse()
    {
        var map = new CelerityDictionary<int, int, Int32WangNaiveHasher>();
        map[0] = 555;
        map[1] = 100;
        map.Remove(0);
        Assert.False(map.ContainsValue(555));
        Assert.True(map.ContainsValue(100));
    }

    [Fact]
    public void CelerityDictionary_AfterClear_ReturnsFalse()
    {
        var map = new CelerityDictionary<int, int, Int32WangNaiveHasher> { [1] = 100, [2] = 200 };
        map[0] = 300;
        map.Clear();
        Assert.False(map.ContainsValue(100));
        Assert.False(map.ContainsValue(200));
        Assert.False(map.ContainsValue(300));
    }

    // ---------------- RobinHoodDictionary ----------------

    [Fact]
    public void RobinHoodDictionary_EmptyMap_ReturnsFalse()
    {
        var map = new RobinHoodDictionary<int, int, Int32WangNaiveHasher>();
        Assert.False(map.ContainsValue(0));
        Assert.False(map.ContainsValue(42));
    }

    [Fact]
    public void RobinHoodDictionary_FindsValueInRegularSlot()
    {
        var map = new RobinHoodDictionary<int, int, Int32WangNaiveHasher> { [1] = 100, [2] = 200, [3] = 300 };
        Assert.True(map.ContainsValue(200));
    }

    [Fact]
    public void RobinHoodDictionary_ReturnsFalseForMissingValue()
    {
        var map = new RobinHoodDictionary<int, int, Int32WangNaiveHasher> { [1] = 100, [2] = 200 };
        Assert.False(map.ContainsValue(999));
    }

    [Fact]
    public void RobinHoodDictionary_FindsValueOnlyInDefaultKeySlot_IntKey()
    {
        var map = new RobinHoodDictionary<int, int, Int32WangNaiveHasher>();
        map[0] = 777;
        Assert.True(map.ContainsValue(777));
    }

    [Fact]
    public void RobinHoodDictionary_FindsValueOnlyInDefaultKeySlot_NullStringKey()
    {
        var map = new RobinHoodDictionary<string, int, StringFnV1AHasher>();
        map[null!] = 777;
        Assert.True(map.ContainsValue(777));
    }

    [Fact]
    public void RobinHoodDictionary_DefaultValueLookup_ZeroValue()
    {
        // EmptyKey slots in the probe array are populated with default(TKey)
        // and default(TValue). ContainsValue must skip those.
        var empty = new RobinHoodDictionary<int, int, Int32WangNaiveHasher>();
        Assert.False(empty.ContainsValue(0));

        var map = new RobinHoodDictionary<int, int, Int32WangNaiveHasher> { [5] = 0, [6] = 1 };
        Assert.True(map.ContainsValue(0));
    }

    [Fact]
    public void RobinHoodDictionary_NullValueLookup_ReferenceType()
    {
        var map = new RobinHoodDictionary<int, string?, Int32WangNaiveHasher>();
        map[1] = "one";
        map[2] = null;
        Assert.True(map.ContainsValue(null));

        var noNulls = new RobinHoodDictionary<int, string, Int32WangNaiveHasher> { [1] = "one", [2] = "two" };
        Assert.False(noNulls.ContainsValue(null));
    }

    [Fact]
    public void RobinHoodDictionary_DuplicateValues_ReturnsTrue()
    {
        var map = new RobinHoodDictionary<int, int, Int32WangNaiveHasher>
        {
            [1] = 42,
            [2] = 42,
            [3] = 42,
        };
        Assert.True(map.ContainsValue(42));
    }

    [Fact]
    public void RobinHoodDictionary_SurvivesResize()
    {
        var map = new RobinHoodDictionary<int, int, Int32WangNaiveHasher>(capacity: 4);
        for (int i = 1; i <= 100; i++)
            map[i] = i * 10;

        Assert.True(map.ContainsValue(770));
        Assert.False(map.ContainsValue(-1));
    }

    [Fact]
    public void RobinHoodDictionary_AfterDefaultKeyRemove_ReturnsFalse()
    {
        var map = new RobinHoodDictionary<int, int, Int32WangNaiveHasher>();
        map[0] = 555;
        map[1] = 100;
        map.Remove(0);
        Assert.False(map.ContainsValue(555));
        Assert.True(map.ContainsValue(100));
    }

    [Fact]
    public void RobinHoodDictionary_AfterClear_ReturnsFalse()
    {
        var map = new RobinHoodDictionary<int, int, Int32WangNaiveHasher> { [1] = 100, [2] = 200 };
        map[0] = 300;
        map.Clear();
        Assert.False(map.ContainsValue(100));
        Assert.False(map.ContainsValue(200));
        Assert.False(map.ContainsValue(300));
    }

    // ---------------- PooledCelerityDictionary ----------------

    [Fact]
    public void PooledCelerityDictionary_EmptyMap_ReturnsFalse()
    {
        using var map = new PooledCelerityDictionary<int, int, Int32WangNaiveHasher>();
        Assert.False(map.ContainsValue(0));
        Assert.False(map.ContainsValue(42));
    }

    [Fact]
    public void PooledCelerityDictionary_FindsValueInRegularSlot()
    {
        using var map = new PooledCelerityDictionary<int, int, Int32WangNaiveHasher> { [1] = 100, [2] = 200, [3] = 300 };
        Assert.True(map.ContainsValue(200));
    }

    [Fact]
    public void PooledCelerityDictionary_ReturnsFalseForMissingValue()
    {
        using var map = new PooledCelerityDictionary<int, int, Int32WangNaiveHasher> { [1] = 100, [2] = 200 };
        Assert.False(map.ContainsValue(999));
    }

    [Fact]
    public void PooledCelerityDictionary_FindsValueOnlyInDefaultKeySlot_IntKey()
    {
        using var map = new PooledCelerityDictionary<int, int, Int32WangNaiveHasher>();
        map[0] = 777;
        Assert.True(map.ContainsValue(777));
    }

    [Fact]
    public void PooledCelerityDictionary_FindsValueOnlyInDefaultKeySlot_NullStringKey()
    {
        using var map = new PooledCelerityDictionary<string, int, StringFnV1AHasher>();
        map[null!] = 777;
        Assert.True(map.ContainsValue(777));
    }

    [Fact]
    public void PooledCelerityDictionary_DefaultValueLookup_ZeroValue()
    {
        using var empty = new PooledCelerityDictionary<int, int, Int32WangNaiveHasher>();
        Assert.False(empty.ContainsValue(0));

        using var map = new PooledCelerityDictionary<int, int, Int32WangNaiveHasher> { [5] = 0, [6] = 1 };
        Assert.True(map.ContainsValue(0));
    }

    [Fact]
    public void PooledCelerityDictionary_NullValueLookup_ReferenceType()
    {
        using var map = new PooledCelerityDictionary<int, string?, Int32WangNaiveHasher>();
        map[1] = "one";
        map[2] = null;
        Assert.True(map.ContainsValue(null));

        using var noNulls = new PooledCelerityDictionary<int, string, Int32WangNaiveHasher> { [1] = "one", [2] = "two" };
        Assert.False(noNulls.ContainsValue(null));
    }

    [Fact]
    public void PooledCelerityDictionary_DuplicateValues_ReturnsTrue()
    {
        using var map = new PooledCelerityDictionary<int, int, Int32WangNaiveHasher>
        {
            [1] = 42,
            [2] = 42,
            [3] = 42,
        };
        Assert.True(map.ContainsValue(42));
    }

    [Fact]
    public void PooledCelerityDictionary_SurvivesResize()
    {
        using var map = new PooledCelerityDictionary<int, int, Int32WangNaiveHasher>(capacity: 4);
        for (int i = 1; i <= 100; i++)
            map[i] = i * 10;

        Assert.True(map.ContainsValue(770));
        Assert.False(map.ContainsValue(-1));
    }

    [Fact]
    public void PooledCelerityDictionary_AfterDefaultKeyRemove_ReturnsFalse()
    {
        using var map = new PooledCelerityDictionary<int, int, Int32WangNaiveHasher>();
        map[0] = 555;
        map[1] = 100;
        map.Remove(0);
        Assert.False(map.ContainsValue(555));
        Assert.True(map.ContainsValue(100));
    }

    [Fact]
    public void PooledCelerityDictionary_AfterClear_ReturnsFalse()
    {
        using var map = new PooledCelerityDictionary<int, int, Int32WangNaiveHasher> { [1] = 100, [2] = 200 };
        map[0] = 300;
        map.Clear();
        Assert.False(map.ContainsValue(100));
        Assert.False(map.ContainsValue(200));
        Assert.False(map.ContainsValue(300));
    }

    // ---------------- SwissDictionary ----------------

    [Fact]
    public void SwissDictionary_EmptyMap_ReturnsFalse()
    {
        var map = new SwissDictionary<int, int, Int32WangNaiveHasher>();
        Assert.False(map.ContainsValue(0));
        Assert.False(map.ContainsValue(42));
    }

    [Fact]
    public void SwissDictionary_FindsValueInRegularSlot()
    {
        var map = new SwissDictionary<int, int, Int32WangNaiveHasher> { [1] = 100, [2] = 200, [3] = 300 };
        Assert.True(map.ContainsValue(200));
    }

    [Fact]
    public void SwissDictionary_ReturnsFalseForMissingValue()
    {
        var map = new SwissDictionary<int, int, Int32WangNaiveHasher> { [1] = 100, [2] = 200 };
        Assert.False(map.ContainsValue(999));
    }

    [Fact]
    public void SwissDictionary_FindsValueOnlyInDefaultKeySlot_IntKey()
    {
        var map = new SwissDictionary<int, int, Int32WangNaiveHasher>();
        map[0] = 777;
        Assert.True(map.ContainsValue(777));
    }

    [Fact]
    public void SwissDictionary_FindsValueOnlyInDefaultKeySlot_NullStringKey()
    {
        var map = new SwissDictionary<string, int, StringFnV1AHasher>();
        map[null!] = 777;
        Assert.True(map.ContainsValue(777));
    }

    [Fact]
    public void SwissDictionary_DefaultValueLookup_ZeroValue()
    {
        // Empty / Deleted slots in the table hold default(TValue); ContainsValue
        // must skip them via the control bytes.
        var empty = new SwissDictionary<int, int, Int32WangNaiveHasher>();
        Assert.False(empty.ContainsValue(0));

        var map = new SwissDictionary<int, int, Int32WangNaiveHasher> { [5] = 0, [6] = 1 };
        Assert.True(map.ContainsValue(0));
    }

    [Fact]
    public void SwissDictionary_NullValueLookup_ReferenceType()
    {
        var map = new SwissDictionary<int, string?, Int32WangNaiveHasher>();
        map[1] = "one";
        map[2] = null;
        Assert.True(map.ContainsValue(null));

        var noNulls = new SwissDictionary<int, string, Int32WangNaiveHasher> { [1] = "one", [2] = "two" };
        Assert.False(noNulls.ContainsValue(null));
    }

    [Fact]
    public void SwissDictionary_DuplicateValues_ReturnsTrue()
    {
        var map = new SwissDictionary<int, int, Int32WangNaiveHasher>
        {
            [1] = 42,
            [2] = 42,
            [3] = 42,
        };
        Assert.True(map.ContainsValue(42));
    }

    [Fact]
    public void SwissDictionary_SurvivesResize()
    {
        var map = new SwissDictionary<int, int, Int32WangNaiveHasher>(capacity: 16);
        for (int i = 1; i <= 100; i++)
            map[i] = i * 10;

        Assert.True(map.ContainsValue(770));
        Assert.False(map.ContainsValue(-1));
    }

    [Fact]
    public void SwissDictionary_AfterDefaultKeyRemove_ReturnsFalse()
    {
        var map = new SwissDictionary<int, int, Int32WangNaiveHasher>();
        map[0] = 555;
        map[1] = 100;
        map.Remove(0);
        Assert.False(map.ContainsValue(555));
        Assert.True(map.ContainsValue(100));
    }

    [Fact]
    public void SwissDictionary_AfterRemove_ReturnsFalse()
    {
        // After a tombstone delete the freed slot's value is cleared, so a removed
        // value must not linger in the control-byte scan.
        var map = new SwissDictionary<int, int, Int32WangNaiveHasher> { [1] = 100, [2] = 200 };
        map.Remove(1);
        Assert.False(map.ContainsValue(100));
        Assert.True(map.ContainsValue(200));
    }

    [Fact]
    public void SwissDictionary_AfterClear_ReturnsFalse()
    {
        var map = new SwissDictionary<int, int, Int32WangNaiveHasher> { [1] = 100, [2] = 200 };
        map[0] = 300;
        map.Clear();
        Assert.False(map.ContainsValue(100));
        Assert.False(map.ContainsValue(200));
        Assert.False(map.ContainsValue(300));
    }

    // ---------------- LinkedDictionary ----------------

    [Fact]
    public void LinkedDictionary_EmptyMap_ReturnsFalse()
    {
        var map = new LinkedDictionary<int, int, Int32WangNaiveHasher>();
        Assert.False(map.ContainsValue(0));
        Assert.False(map.ContainsValue(42));
    }

    [Fact]
    public void LinkedDictionary_FindsValueInRegularSlot()
    {
        var map = new LinkedDictionary<int, int, Int32WangNaiveHasher> { [1] = 100, [2] = 200, [3] = 300 };
        Assert.True(map.ContainsValue(200));
    }

    [Fact]
    public void LinkedDictionary_ReturnsFalseForMissingValue()
    {
        var map = new LinkedDictionary<int, int, Int32WangNaiveHasher> { [1] = 100, [2] = 200 };
        Assert.False(map.ContainsValue(999));
    }

    [Fact]
    public void LinkedDictionary_FindsValueOnlyInDefaultKeySlot_IntKey()
    {
        var map = new LinkedDictionary<int, int, Int32WangNaiveHasher>();
        map[0] = 777;
        Assert.True(map.ContainsValue(777));
    }

    [Fact]
    public void LinkedDictionary_FindsValueOnlyInDefaultKeySlot_NullStringKey()
    {
        var map = new LinkedDictionary<string, int, StringFnV1AHasher>();
        map[null!] = 777;
        Assert.True(map.ContainsValue(777));
    }

    [Fact]
    public void LinkedDictionary_DefaultValueLookup_ZeroValue()
    {
        // Unused and freed entries hold default(TValue); ContainsValue walks only
        // the order list, so it never sees them.
        var empty = new LinkedDictionary<int, int, Int32WangNaiveHasher>();
        Assert.False(empty.ContainsValue(0));

        var map = new LinkedDictionary<int, int, Int32WangNaiveHasher> { [5] = 0, [6] = 1 };
        Assert.True(map.ContainsValue(0));
    }

    [Fact]
    public void LinkedDictionary_NullValueLookup_ReferenceType()
    {
        var map = new LinkedDictionary<int, string?, Int32WangNaiveHasher>();
        map[1] = "one";
        map[2] = null;
        Assert.True(map.ContainsValue(null));

        var noNulls = new LinkedDictionary<int, string, Int32WangNaiveHasher> { [1] = "one", [2] = "two" };
        Assert.False(noNulls.ContainsValue(null));
    }

    [Fact]
    public void LinkedDictionary_DuplicateValues_ReturnsTrue()
    {
        var map = new LinkedDictionary<int, int, Int32WangNaiveHasher>
        {
            [1] = 42,
            [2] = 42,
            [3] = 42,
        };
        Assert.True(map.ContainsValue(42));
    }

    [Fact]
    public void LinkedDictionary_SurvivesResize()
    {
        var map = new LinkedDictionary<int, int, Int32WangNaiveHasher>(capacity: 16);
        for (int i = 1; i <= 100; i++)
            map[i] = i * 10;

        Assert.True(map.ContainsValue(770));
        Assert.False(map.ContainsValue(-1));
    }

    [Fact]
    public void LinkedDictionary_AfterDefaultKeyRemove_ReturnsFalse()
    {
        var map = new LinkedDictionary<int, int, Int32WangNaiveHasher>();
        map[0] = 555;
        map[1] = 100;
        map.Remove(0);
        Assert.False(map.ContainsValue(555));
        Assert.True(map.ContainsValue(100));
    }

    [Fact]
    public void LinkedDictionary_AfterRemove_ReturnsFalse()
    {
        // A removed entry goes on the free list with its value cleared, and leaves
        // the order list that ContainsValue walks.
        var map = new LinkedDictionary<int, int, Int32WangNaiveHasher> { [1] = 100, [2] = 200 };
        map.Remove(1);
        Assert.False(map.ContainsValue(100));
        Assert.True(map.ContainsValue(200));
    }

    [Fact]
    public void LinkedDictionary_AfterClear_ReturnsFalse()
    {
        var map = new LinkedDictionary<int, int, Int32WangNaiveHasher> { [1] = 100, [2] = 200 };
        map[0] = 300;
        map.Clear();
        Assert.False(map.ContainsValue(100));
        Assert.False(map.ContainsValue(200));
        Assert.False(map.ContainsValue(300));
    }

    // ---------------- BiDictionary ----------------

    [Fact]
    public void BiDictionary_EmptyMap_ReturnsFalse()
    {
        var map = new BiDictionary<int, int, Int32WangNaiveHasher, Int32WangNaiveHasher>();
        Assert.False(map.ContainsValue(0));
        Assert.False(map.ContainsValue(42));
    }

    [Fact]
    public void BiDictionary_FindsValueInRegularSlot()
    {
        var map = new BiDictionary<int, int, Int32WangNaiveHasher, Int32WangNaiveHasher> { [1] = 100, [2] = 200, [3] = 300 };
        Assert.True(map.ContainsValue(200));
    }

    [Fact]
    public void BiDictionary_ReturnsFalseForMissingValue()
    {
        var map = new BiDictionary<int, int, Int32WangNaiveHasher, Int32WangNaiveHasher> { [1] = 100, [2] = 200 };
        Assert.False(map.ContainsValue(999));
    }

    [Fact]
    public void BiDictionary_FindsValueOnlyInDefaultKeySlot_IntKey()
    {
        var map = new BiDictionary<int, int, Int32WangNaiveHasher, Int32WangNaiveHasher>();
        map[0] = 777;
        Assert.True(map.ContainsValue(777));
    }

    [Fact]
    public void BiDictionary_FindsValueOnlyInDefaultKeySlot_NullStringKey()
    {
        var map = new BiDictionary<string, int, StringFnV1AHasher, Int32WangNaiveHasher>();
        map[null!] = 777;
        Assert.True(map.ContainsValue(777));
    }

    [Fact]
    public void BiDictionary_DefaultValueLookup_ZeroValue()
    {
        // ContainsValue is a value-chain lookup, so unused entries holding default(TValue) are never
        // reached; the default value itself is chained under hash 0 like any other.
        var empty = new BiDictionary<int, int, Int32WangNaiveHasher, Int32WangNaiveHasher>();
        Assert.False(empty.ContainsValue(0));

        var map = new BiDictionary<int, int, Int32WangNaiveHasher, Int32WangNaiveHasher> { [5] = 0, [6] = 1 };
        Assert.True(map.ContainsValue(0));
    }

    [Fact]
    public void BiDictionary_NullValueLookup_ReferenceType()
    {
        var map = new BiDictionary<int, string?, Int32WangNaiveHasher, DefaultHasher<string?>>();
        map[1] = "one";
        map[2] = null;
        Assert.True(map.ContainsValue(null));

        var noNulls = new BiDictionary<int, string?, Int32WangNaiveHasher, DefaultHasher<string?>> { [1] = "one", [2] = "two" };
        Assert.False(noNulls.ContainsValue(null));
    }

    [Fact]
    public void BiDictionary_DuplicateValue_IsRejected_AndStillFound()
    {
        // The rest of the family accepts a value under several keys; a BiDictionary refuses the
        // second key, so the value stays found under its one key.
        var map = new BiDictionary<int, int, Int32WangNaiveHasher, Int32WangNaiveHasher> { [1] = 42 };
        Assert.Throws<ArgumentException>(() => map[2] = 42);
        Assert.True(map.ContainsValue(42));
        Assert.False(map.ContainsKey(2));
    }

    [Fact]
    public void BiDictionary_AfterOverwrite_TracksTheNewValueOnly()
    {
        var map = new BiDictionary<int, int, Int32WangNaiveHasher, Int32WangNaiveHasher> { [1] = 100, [2] = 200 };
        map[1] = 150;
        Assert.False(map.ContainsValue(100));
        Assert.True(map.ContainsValue(150));
        Assert.True(map.ContainsValue(200));
    }

    [Fact]
    public void BiDictionary_SurvivesResize()
    {
        var map = new BiDictionary<int, int, Int32WangNaiveHasher, Int32WangNaiveHasher>(capacity: 16);
        for (int i = 1; i <= 100; i++)
            map[i] = i * 10;

        Assert.True(map.ContainsValue(770));
        Assert.False(map.ContainsValue(-1));
    }

    [Fact]
    public void BiDictionary_AfterDefaultKeyRemove_ReturnsFalse()
    {
        var map = new BiDictionary<int, int, Int32WangNaiveHasher, Int32WangNaiveHasher>();
        map[0] = 555;
        map[1] = 100;
        map.Remove(0);
        Assert.False(map.ContainsValue(555));
        Assert.True(map.ContainsValue(100));
    }

    [Fact]
    public void BiDictionary_AfterRemove_ReturnsFalse()
    {
        // A removal unlinks the entry from its value chain and moves the last entry into the hole;
        // the moved entry's value must still be found.
        var map = new BiDictionary<int, int, Int32WangNaiveHasher, Int32WangNaiveHasher> { [1] = 100, [2] = 200, [3] = 300 };
        map.Remove(1);
        Assert.False(map.ContainsValue(100));
        Assert.True(map.ContainsValue(200));
        Assert.True(map.ContainsValue(300));
    }

    [Fact]
    public void BiDictionary_AfterClear_ReturnsFalse()
    {
        var map = new BiDictionary<int, int, Int32WangNaiveHasher, Int32WangNaiveHasher> { [1] = 100, [2] = 200 };
        map[0] = 300;
        map.Clear();
        Assert.False(map.ContainsValue(100));
        Assert.False(map.ContainsValue(200));
        Assert.False(map.ContainsValue(300));
    }

    // ---------------- HashCachingDictionary ----------------

    [Fact]
    public void HashCachingDictionary_EmptyMap_ReturnsFalse()
    {
        var map = new HashCachingDictionary<int, int, Int32WangNaiveHasher>();
        Assert.False(map.ContainsValue(0));
        Assert.False(map.ContainsValue(42));
    }

    [Fact]
    public void HashCachingDictionary_FindsValueInRegularSlot()
    {
        var map = new HashCachingDictionary<int, int, Int32WangNaiveHasher> { [1] = 100, [2] = 200, [3] = 300 };
        Assert.True(map.ContainsValue(200));
    }

    [Fact]
    public void HashCachingDictionary_ReturnsFalseForMissingValue()
    {
        var map = new HashCachingDictionary<int, int, Int32WangNaiveHasher> { [1] = 100, [2] = 200 };
        Assert.False(map.ContainsValue(999));
    }

    [Fact]
    public void HashCachingDictionary_FindsValueOnlyInDefaultKeySlot_IntKey()
    {
        var map = new HashCachingDictionary<int, int, Int32WangNaiveHasher>();
        map[0] = 777;
        Assert.True(map.ContainsValue(777));
    }

    [Fact]
    public void HashCachingDictionary_FindsValueOnlyInDefaultKeySlot_NullStringKey()
    {
        var map = new HashCachingDictionary<string, int, StringFnV1AHasher>();
        map[null!] = 777;
        Assert.True(map.ContainsValue(777));
    }

    [Fact]
    public void HashCachingDictionary_DefaultValueLookup_ZeroValue()
    {
        // Empty / Deleted slots in the table hold default(TValue); ContainsValue
        // must skip them via the control bytes.
        var empty = new HashCachingDictionary<int, int, Int32WangNaiveHasher>();
        Assert.False(empty.ContainsValue(0));

        var map = new HashCachingDictionary<int, int, Int32WangNaiveHasher> { [5] = 0, [6] = 1 };
        Assert.True(map.ContainsValue(0));
    }

    [Fact]
    public void HashCachingDictionary_NullValueLookup_ReferenceType()
    {
        var map = new HashCachingDictionary<int, string?, Int32WangNaiveHasher>();
        map[1] = "one";
        map[2] = null;
        Assert.True(map.ContainsValue(null));

        var noNulls = new HashCachingDictionary<int, string, Int32WangNaiveHasher> { [1] = "one", [2] = "two" };
        Assert.False(noNulls.ContainsValue(null));
    }

    [Fact]
    public void HashCachingDictionary_DuplicateValues_ReturnsTrue()
    {
        var map = new HashCachingDictionary<int, int, Int32WangNaiveHasher>
        {
            [1] = 42,
            [2] = 42,
            [3] = 42,
        };
        Assert.True(map.ContainsValue(42));
    }

    [Fact]
    public void HashCachingDictionary_SurvivesResize()
    {
        var map = new HashCachingDictionary<int, int, Int32WangNaiveHasher>(capacity: 16);
        for (int i = 1; i <= 100; i++)
            map[i] = i * 10;

        Assert.True(map.ContainsValue(770));
        Assert.False(map.ContainsValue(-1));
    }

    [Fact]
    public void HashCachingDictionary_AfterDefaultKeyRemove_ReturnsFalse()
    {
        var map = new HashCachingDictionary<int, int, Int32WangNaiveHasher>();
        map[0] = 555;
        map[1] = 100;
        map.Remove(0);
        Assert.False(map.ContainsValue(555));
        Assert.True(map.ContainsValue(100));
    }

    [Fact]
    public void HashCachingDictionary_AfterRemove_ReturnsFalse()
    {
        // After a tombstone delete the freed slot's value is cleared, so a removed
        // value must not linger in the control-byte scan.
        var map = new HashCachingDictionary<int, int, Int32WangNaiveHasher> { [1] = 100, [2] = 200 };
        map.Remove(1);
        Assert.False(map.ContainsValue(100));
        Assert.True(map.ContainsValue(200));
    }

    [Fact]
    public void HashCachingDictionary_AfterClear_ReturnsFalse()
    {
        var map = new HashCachingDictionary<int, int, Int32WangNaiveHasher> { [1] = 100, [2] = 200 };
        map[0] = 300;
        map.Clear();
        Assert.False(map.ContainsValue(100));
        Assert.False(map.ContainsValue(200));
        Assert.False(map.ContainsValue(300));
    }

    // ---------------- FrozenCelerityDictionary ----------------
    // Read-only, so the resize / remove / clear variants do not apply.

    private static FrozenCelerityDictionary<TValue> Frozen<TValue>(
        params (string key, TValue value)[] pairs)
        => new FrozenCelerityDictionary<TValue>(
            pairs.Select(p => new KeyValuePair<string, TValue>(p.key, p.value)));

    [Fact]
    public void FrozenCelerityDictionary_EmptyMap_ReturnsFalse()
    {
        var map = Frozen<int>();
        Assert.False(map.ContainsValue(0));
        Assert.False(map.ContainsValue(42));
    }

    [Fact]
    public void FrozenCelerityDictionary_FindsValueInRegularSlot()
    {
        var map = Frozen(("a", 100), ("b", 200), ("c", 300));
        Assert.True(map.ContainsValue(200));
    }

    [Fact]
    public void FrozenCelerityDictionary_ReturnsFalseForMissingValue()
    {
        var map = Frozen(("a", 100), ("b", 200));
        Assert.False(map.ContainsValue(999));
    }

    [Fact]
    public void FrozenCelerityDictionary_FindsValueOnlyInNullKeySlot()
    {
        var map = Frozen<int>((null!, 777));
        Assert.True(map.ContainsValue(777));
    }

    [Fact]
    public void FrozenCelerityDictionary_DefaultValueLookup_ZeroValue()
    {
        // Empty slots in the frozen table hold default(TValue); ContainsValue must
        // skip them and only report a real entry whose value is the default.
        var empty = Frozen<int>();
        Assert.False(empty.ContainsValue(0));

        var map = Frozen(("a", 0), ("b", 1));
        Assert.True(map.ContainsValue(0));
    }

    [Fact]
    public void FrozenCelerityDictionary_NullValueLookup_ReferenceType()
    {
        var map = Frozen(("a", "one"), ("b", (string?)null));
        Assert.True(map.ContainsValue(null));

        var noNulls = Frozen(("a", "one"), ("b", "two"));
        Assert.False(noNulls.ContainsValue(null));
    }

    [Fact]
    public void FrozenCelerityDictionary_DuplicateValues_ReturnsTrue()
    {
        var map = Frozen(("a", 42), ("b", 42), ("c", 42));
        Assert.True(map.ContainsValue(42));
    }

    // ---------------- CelerityMultiMap ----------------
    // ContainsValue scans every value group (plus the out-of-band default-key
    // group), matching BCL ContainsValue semantics across the whole map.

    [Fact]
    public void CelerityMultiMap_EmptyMap_ReturnsFalse()
    {
        var map = new CelerityMultiMap<string, int, StringFnV1AHasher>();
        Assert.False(map.ContainsValue(0));
        Assert.False(map.ContainsValue(42));
    }

    [Fact]
    public void CelerityMultiMap_FindsValueInRegularGroup()
    {
        var map = new CelerityMultiMap<string, int, StringFnV1AHasher>();
        map.Add("a", 100);
        map.Add("a", 200);
        map.Add("b", 300);
        Assert.True(map.ContainsValue(200));
        Assert.True(map.ContainsValue(300));
    }

    [Fact]
    public void CelerityMultiMap_ReturnsFalseForMissingValue()
    {
        var map = new CelerityMultiMap<string, int, StringFnV1AHasher>();
        map.Add("a", 100);
        map.Add("b", 200);
        Assert.False(map.ContainsValue(999));
    }

    [Fact]
    public void CelerityMultiMap_FindsValueOnlyInDefaultKeyGroup()
    {
        var map = new CelerityMultiMap<string, int, StringFnV1AHasher>();
        map.Add(null!, 777);
        Assert.True(map.ContainsValue(777));
    }

    [Fact]
    public void CelerityMultiMap_NullValueLookup_ReferenceType()
    {
        var map = new CelerityMultiMap<string, string, StringFnV1AHasher>();
        map.Add("a", "one");
        map.Add("b", null!);
        Assert.True(map.ContainsValue(null));

        var noNulls = new CelerityMultiMap<string, string, StringFnV1AHasher>();
        noNulls.Add("a", "one");
        noNulls.Add("b", "two");
        Assert.False(noNulls.ContainsValue(null));
    }

    [Fact]
    public void CelerityMultiMap_DuplicateValues_ReturnsTrue()
    {
        var map = new CelerityMultiMap<string, int, StringFnV1AHasher>();
        map.Add("a", 42);
        map.Add("b", 42);
        Assert.True(map.ContainsValue(42));
    }

    // ---------------- SmallDictionary ----------------

    [Fact]
    public void SmallDictionary_EmptyMap_ReturnsFalse()
    {
        var map = new SmallDictionary<int, int>();
        Assert.False(map.ContainsValue(0));
        Assert.False(map.ContainsValue(42));
    }

    [Fact]
    public void SmallDictionary_FindsValueInRegularSlot()
    {
        var map = new SmallDictionary<int, int> { [1] = 100, [2] = 200, [3] = 300 };
        Assert.True(map.ContainsValue(200));
    }

    [Fact]
    public void SmallDictionary_ReturnsFalseForMissingValue()
    {
        var map = new SmallDictionary<int, int> { [1] = 100, [2] = 200 };
        Assert.False(map.ContainsValue(999));
    }

    [Fact]
    public void SmallDictionary_DefaultValueLookup_ZeroValue()
    {
        // A stored value of 0 must be reachable; an empty map must NOT report 0
        // (the unused tail of the backing array must be excluded from the scan).
        var map = new SmallDictionary<int, int> { [5] = 0, [6] = 1 };
        Assert.True(map.ContainsValue(0));

        var empty = new SmallDictionary<int, int>();
        Assert.False(empty.ContainsValue(0));
    }

    [Fact]
    public void SmallDictionary_AfterRemove_DoesNotReportRemovedValue()
    {
        // Removal swaps the last entry into the gap and clears the freed tail
        // slot, so a removed value must not linger in the scan range.
        var map = new SmallDictionary<int, int> { [1] = 100, [2] = 200, [3] = 300 };
        Assert.True(map.Remove(2));
        Assert.False(map.ContainsValue(200));
        Assert.True(map.ContainsValue(100));
        Assert.True(map.ContainsValue(300));
    }

    [Fact]
    public void SmallDictionary_NullValue_ReturnsTrue_WhenPresent()
    {
        var map = new SmallDictionary<int, string?> { [1] = null, [2] = "x" };
        Assert.True(map.ContainsValue(null));
    }

    // ---------------- BTreeDictionary ----------------

    [Fact]
    public void BTreeDictionary_EmptyMap_ReturnsFalse()
    {
        var map = new BTreeDictionary<int, int>();
        Assert.False(map.ContainsValue(0));
        Assert.False(map.ContainsValue(42));
    }

    [Fact]
    public void BTreeDictionary_FindsValueInRegularSlot()
    {
        var map = new BTreeDictionary<int, int> { [1] = 100, [2] = 200, [3] = 300 };
        Assert.True(map.ContainsValue(200));
    }

    [Fact]
    public void BTreeDictionary_ReturnsFalseForMissingValue()
    {
        var map = new BTreeDictionary<int, int> { [1] = 100, [2] = 200 };
        Assert.False(map.ContainsValue(999));
    }

    [Fact]
    public void BTreeDictionary_DefaultValueLookup_ZeroValue()
    {
        var map = new BTreeDictionary<int, int> { [5] = 0, [6] = 1 };
        Assert.True(map.ContainsValue(0));

        var empty = new BTreeDictionary<int, int>();
        Assert.False(empty.ContainsValue(0));
    }

    [Fact]
    public void BTreeDictionary_AfterRemove_DoesNotReportRemovedValue()
    {
        var map = new BTreeDictionary<int, int> { [1] = 100, [2] = 200, [3] = 300 };
        Assert.True(map.Remove(2));
        Assert.False(map.ContainsValue(200));
        Assert.True(map.ContainsValue(100));
        Assert.True(map.ContainsValue(300));
    }

    [Fact]
    public void BTreeDictionary_FindsValue_AcrossMultipleLevels()
    {
        // The scan walks the in-order enumeration, so this also pins that a value stored deep in the tree -
        // and one promoted into an internal node by a split - is still reachable.
        var map = new BTreeDictionary<int, int>();
        for (int i = 0; i < 2000; i++)
            map[i] = i * 3;

        Assert.True(map.ContainsValue(0));
        Assert.True(map.ContainsValue(31 * 3));
        Assert.True(map.ContainsValue(1999 * 3));
        Assert.False(map.ContainsValue(2000 * 3));
    }

    [Fact]
    public void BTreeDictionary_NullValue_ReturnsTrue_WhenPresent()
    {
        var map = new BTreeDictionary<int, string?> { [1] = null, [2] = "x" };
        Assert.True(map.ContainsValue(null));
    }

    // ---------------- RankedDictionary ----------------

    [Fact]
    public void RankedDictionary_EmptyMap_ReturnsFalse()
    {
        var map = new RankedDictionary<int, int>();
        Assert.False(map.ContainsValue(0));
        Assert.False(map.ContainsValue(42));
    }

    [Fact]
    public void RankedDictionary_FindsValueInRegularSlot()
    {
        var map = new RankedDictionary<int, int> { [1] = 100, [2] = 200, [3] = 300 };
        Assert.True(map.ContainsValue(200));
    }

    [Fact]
    public void RankedDictionary_ReturnsFalseForMissingValue()
    {
        var map = new RankedDictionary<int, int> { [1] = 100, [2] = 200 };
        Assert.False(map.ContainsValue(999));
    }

    [Fact]
    public void RankedDictionary_DefaultValueLookup_ZeroValue()
    {
        var map = new RankedDictionary<int, int> { [5] = 0, [6] = 1 };
        Assert.True(map.ContainsValue(0));

        var empty = new RankedDictionary<int, int>();
        Assert.False(empty.ContainsValue(0));
    }

    [Fact]
    public void RankedDictionary_AfterRemove_DoesNotReportRemovedValue()
    {
        var map = new RankedDictionary<int, int> { [1] = 100, [2] = 200, [3] = 300 };
        Assert.True(map.Remove(2));
        Assert.False(map.ContainsValue(200));
        Assert.True(map.ContainsValue(100));
        Assert.True(map.ContainsValue(300));
    }

    [Fact]
    public void RankedDictionary_FindsValue_AcrossSeveralBuckets()
    {
        // The scan walks every live bucket's value array, so this pins that a value in a bucket created by a
        // split - not only the first one - is still reachable.
        var map = new RankedDictionary<int, int>();
        for (int i = 0; i < 2000; i++)
            map[i] = i * 3;

        Assert.True(map.ContainsValue(0));
        Assert.True(map.ContainsValue(31 * 3));
        Assert.True(map.ContainsValue(1999 * 3));
        Assert.False(map.ContainsValue(2000 * 3));
    }

    [Fact]
    public void RankedDictionary_NullValue_ReturnsTrue_WhenPresent()
    {
        var map = new RankedDictionary<int, string?> { [1] = null, [2] = "x" };
        Assert.True(map.ContainsValue(null));
    }

    // ---------------- PersistentHashMap ----------------
    // The scan walks the trie's enumeration, so what is pinned here is that a value in a leaf several levels
    // down, one in a collision node, and the one in the out-of-band default-key slot are all reachable.

    [Fact]
    public void PersistentHashMap_EmptyMap_ReturnsFalse()
    {
        PersistentHashMap<int, int, Int32WangNaiveHasher> map =
            PersistentHashMap<int, int, Int32WangNaiveHasher>.Empty;

        Assert.False(map.ContainsValue(0));
        Assert.False(map.ContainsValue(42));
    }

    [Fact]
    public void PersistentHashMap_FindsValueInTheTrie()
    {
        PersistentHashMap<int, int, Int32WangNaiveHasher> map =
            PersistentHashMap<int, int, Int32WangNaiveHasher>.Empty
                .Add(1, 100)
                .Add(2, 200)
                .Add(3, 300);

        Assert.True(map.ContainsValue(200));
        Assert.False(map.ContainsValue(999));
    }

    [Fact]
    public void PersistentHashMap_FindsValueInTheDefaultKeySlot()
    {
        PersistentHashMap<int, int, Int32WangNaiveHasher> map =
            PersistentHashMap<int, int, Int32WangNaiveHasher>.Empty.Add(0, 7).Add(1, 100);

        Assert.True(map.ContainsValue(7));
    }

    [Fact]
    public void PersistentHashMap_AfterRemove_DoesNotReportRemovedValue()
    {
        PersistentHashMap<int, int, Int32WangNaiveHasher> map =
            PersistentHashMap<int, int, Int32WangNaiveHasher>.Empty
                .Add(1, 100)
                .Add(2, 200)
                .Add(3, 300);

        PersistentHashMap<int, int, Int32WangNaiveHasher> without = map.Remove(2);

        Assert.False(without.ContainsValue(200));
        Assert.True(without.ContainsValue(100));
        Assert.True(without.ContainsValue(300));
        Assert.True(map.ContainsValue(200));
    }

    [Fact]
    public void PersistentHashMap_FindsValue_AcrossMultipleLevels()
    {
        PersistentHashMap<int, int, Int32WangNaiveHasher> map =
            PersistentHashMap<int, int, Int32WangNaiveHasher>.Empty;

        for (int i = 1; i < 2_000; i++)
            map = map.Add(i, i * 3);

        Assert.True(map.ContainsValue(3));
        Assert.True(map.ContainsValue(1_999 * 3));
        Assert.False(map.ContainsValue(2_000 * 3));
    }

    [Fact]
    public void PersistentHashMap_NullValue_ReturnsTrue_WhenPresent()
    {
        PersistentHashMap<int, string?, Int32WangNaiveHasher> map =
            PersistentHashMap<int, string?, Int32WangNaiveHasher>.Empty.Add(1, null).Add(2, "x");

        Assert.True(map.ContainsValue(null));
    }

    // ---------------- PersistentSortedMap ----------------
    // The scan walks the leaves in key order, so what is pinned here is that a value in a leaf past the first
    // split is reachable, and that the default key is an ordinary inline entry rather than an out-of-band slot.

    [Fact]
    public void PersistentSortedMap_EmptyMap_ReturnsFalse()
    {
        PersistentSortedMap<int, int, DefaultComparer<int>> map =
            PersistentSortedMap<int, int, DefaultComparer<int>>.Empty;

        Assert.False(map.ContainsValue(0));
        Assert.False(map.ContainsValue(42));
    }

    [Fact]
    public void PersistentSortedMap_FindsValueInTheTree()
    {
        PersistentSortedMap<int, int, DefaultComparer<int>> map =
            PersistentSortedMap<int, int, DefaultComparer<int>>.Empty
                .Add(1, 100)
                .Add(2, 200)
                .Add(3, 300);

        Assert.True(map.ContainsValue(200));
        Assert.False(map.ContainsValue(999));
    }

    [Fact]
    public void PersistentSortedMap_FindsValueUnderTheDefaultKey()
    {
        PersistentSortedMap<int, int, DefaultComparer<int>> map =
            PersistentSortedMap<int, int, DefaultComparer<int>>.Empty.Add(0, 7).Add(1, 100);

        Assert.True(map.ContainsValue(7));
    }

    [Fact]
    public void PersistentSortedMap_AfterRemove_DoesNotReportRemovedValue()
    {
        PersistentSortedMap<int, int, DefaultComparer<int>> map =
            PersistentSortedMap<int, int, DefaultComparer<int>>.Empty
                .Add(1, 100)
                .Add(2, 200)
                .Add(3, 300);

        PersistentSortedMap<int, int, DefaultComparer<int>> without = map.Remove(2);

        Assert.False(without.ContainsValue(200));
        Assert.True(without.ContainsValue(100));
        Assert.True(without.ContainsValue(300));
        Assert.True(map.ContainsValue(200));
    }

    [Fact]
    public void PersistentSortedMap_FindsValue_AcrossMultipleLevels()
    {
        PersistentSortedMap<int, int, DefaultComparer<int>> map =
            PersistentSortedMap<int, int, DefaultComparer<int>>.Empty;

        // 2,000 entries is well past one leaf of 32, so the tree is at least three levels deep.
        for (int i = 1; i < 2_000; i++)
            map = map.Add(i, i * 3);

        Assert.True(map.ContainsValue(3));
        Assert.True(map.ContainsValue(1_999 * 3));
        Assert.False(map.ContainsValue(2_000 * 3));
    }

    [Fact]
    public void PersistentSortedMap_NullValue_ReturnsTrue_WhenPresent()
    {
        PersistentSortedMap<int, string?, DefaultComparer<int>> map =
            PersistentSortedMap<int, string?, DefaultComparer<int>>.Empty.Add(1, null).Add(2, "x");

        Assert.True(map.ContainsValue(null));
    }
    // ---------------- SparseMap ----------------
    // The scan walks the dense value prefix, which holds exactly the present entries — so what is
    // pinned here is that a swap-removed entry's value does not linger behind the count, and that
    // key 0 is an ordinary key rather than an out-of-band slot.

    [Fact]
    public void SparseMap_EmptyMap_ReturnsFalse()
    {
        var map = new SparseMap<int>(64);

        Assert.False(map.ContainsValue(0));
        Assert.False(map.ContainsValue(42));
    }

    [Fact]
    public void SparseMap_FindsValueInTheDenseArray()
    {
        var map = new SparseMap<int>(64) { [1] = 100, [2] = 200, [3] = 300 };

        Assert.True(map.ContainsValue(200));
        Assert.False(map.ContainsValue(999));
    }

    [Fact]
    public void SparseMap_FindsValueUnderTheZeroKey()
    {
        var map = new SparseMap<int>(64) { [0] = 7, [1] = 100 };

        Assert.True(map.ContainsValue(7));
    }

    [Fact]
    public void SparseMap_AfterRemove_DoesNotReportRemovedValue()
    {
        var map = new SparseMap<int>(64) { [1] = 100, [2] = 200, [3] = 300 };

        Assert.True(map.Remove(2));

        Assert.False(map.ContainsValue(200));
        Assert.True(map.ContainsValue(100));
        Assert.True(map.ContainsValue(300));
    }

    [Fact]
    public void SparseMap_AfterClear_ReportsNothing()
    {
        var map = new SparseMap<int>(64) { [1] = 100, [2] = 200 };

        map.Clear();

        Assert.False(map.ContainsValue(100));
        Assert.False(map.ContainsValue(200));
    }

    [Fact]
    public void SparseMap_NullValue_ReturnsTrue_WhenPresent()
    {
        var map = new SparseMap<string?>(64) { [1] = null, [2] = "x" };

        Assert.True(map.ContainsValue(null));
    }

    // ---------------- SlotMap ----------------
    // The scan walks the issued slots and skips vacant ones; what is pinned is that a removed
    // value is not reported from its vacant slot, and that a cleared map's values are gone too.

    [Fact]
    public void SlotMap_EmptyMap_ReturnsFalse()
    {
        var map = new SlotMap<int>();

        Assert.False(map.ContainsValue(0));
        Assert.False(map.ContainsValue(42));
    }

    [Fact]
    public void SlotMap_FindsAValueInALiveSlot()
    {
        var map = new SlotMap<int>();
        map.Add(100);
        map.Add(200);
        map.Add(300);

        Assert.True(map.ContainsValue(200));
        Assert.False(map.ContainsValue(999));
    }

    [Fact]
    public void SlotMap_AfterRemove_DoesNotReportRemovedValue()
    {
        var map = new SlotMap<int>();
        SlotKey first = map.Add(100);
        map.Add(200);
        map.Add(300);

        Assert.True(map.Remove(first));

        Assert.False(map.ContainsValue(100));
        Assert.True(map.ContainsValue(200));
        Assert.True(map.ContainsValue(300));
    }

    [Fact]
    public void SlotMap_AfterClear_ReportsNothing()
    {
        var map = new SlotMap<int>();
        map.Add(100);
        map.Add(200);

        map.Clear();

        Assert.False(map.ContainsValue(100));
        Assert.False(map.ContainsValue(200));
    }

    [Fact]
    public void SlotMap_NullValue_ReturnsTrue_WhenPresent()
    {
        var map = new SlotMap<string?>();
        map.Add(null);
        map.Add("x");

        Assert.True(map.ContainsValue(null));
    }

    // ---------------- FrozenSortedMap ----------------
    // Read-only and integer-keyed, so the resize / remove / clear variants and the null-key slot do not apply.
    // ContainsValue is a linear scan of the value array, which holds exactly Count values: there are no empty
    // slots holding default(TValue) for it to mistake for a real entry.

    private static FrozenSortedMap<int, TValue> FrozenSorted<TValue>(params (int key, TValue value)[] pairs)
        => new(pairs.Select(p => new KeyValuePair<int, TValue>(p.key, p.value)));

    [Fact]
    public void FrozenSortedMap_EmptyMap_ReturnsFalse()
    {
        var map = FrozenSorted<int>();
        Assert.False(map.ContainsValue(0));
        Assert.False(map.ContainsValue(42));
    }

    [Fact]
    public void FrozenSortedMap_FindsValue_AndReturnsFalseForMissingValue()
    {
        var map = FrozenSorted((3, 300), (1, 100), (2, 200));
        Assert.True(map.ContainsValue(200));
        Assert.False(map.ContainsValue(999));
    }

    [Fact]
    public void FrozenSortedMap_DefaultValueLookup_ZeroValue()
    {
        // 3 entries in a 16-key int node: the key padding has no values behind it, so 0 is found only when an
        // entry really maps to it.
        Assert.False(FrozenSorted((1, 5), (2, 6), (3, 7)).ContainsValue(0));
        Assert.True(FrozenSorted((0, 0), (1, 1)).ContainsValue(0));
    }

    [Fact]
    public void FrozenSortedMap_NullValueLookup_ReferenceType()
    {
        Assert.True(FrozenSorted((1, "one"), (2, (string?)null)).ContainsValue(null));
        Assert.False(FrozenSorted<string?>((1, "one"), (2, "two")).ContainsValue(null));
    }

    // ---------------- IpPrefixTable ----------------
    // Read-only, so the resize / remove / clear variants do not apply, and a prefix is never a null key.
    // ContainsValue is a linear scan of the value array, which holds exactly Count values, IPv4 and IPv6
    // together: no empty slot holds default(TValue) for it to mistake for a real entry.

    private static IpPrefixTable<TValue> IpPrefixes<TValue>(params (string prefix, TValue value)[] pairs)
        => new(pairs.Select(p => new KeyValuePair<System.Net.IPNetwork, TValue>(System.Net.IPNetwork.Parse(p.prefix), p.value)));

    [Fact]
    public void IpPrefixTable_EmptyTable_ReturnsFalse()
    {
        var table = IpPrefixes<int>();
        Assert.False(table.ContainsValue(0));
        Assert.False(table.ContainsValue(42));
    }

    [Fact]
    public void IpPrefixTable_FindsValue_InEitherFamily_AndReturnsFalseForMissingValue()
    {
        var table = IpPrefixes(("10.0.0.0/8", 100), ("2001:db8::/32", 200));
        Assert.True(table.ContainsValue(100));
        Assert.True(table.ContainsValue(200));
        Assert.False(table.ContainsValue(999));
    }

    [Fact]
    public void IpPrefixTable_DefaultValueLookup_ZeroValue()
    {
        Assert.False(IpPrefixes(("10.0.0.0/8", 5), ("::/0", 6)).ContainsValue(0));
        Assert.True(IpPrefixes(("10.0.0.0/8", 0)).ContainsValue(0));
    }

    [Fact]
    public void IpPrefixTable_NullValueLookup_ReferenceType()
    {
        Assert.True(IpPrefixes(("10.0.0.0/8", "ten"), ("0.0.0.0/0", (string?)null)).ContainsValue(null));
        Assert.False(IpPrefixes<string?>(("10.0.0.0/8", "ten")).ContainsValue(null));
    }
}
