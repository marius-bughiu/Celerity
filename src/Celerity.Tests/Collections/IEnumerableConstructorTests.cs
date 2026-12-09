using Celerity.Collections;
using Celerity.Hashing;

namespace Celerity.Tests.Collections;

/// <summary>
/// Tests for the <c>IEnumerable&lt;KeyValuePair&lt;TKey, TValue&gt;&gt;</c>
/// constructor on <see cref="IntDictionary{TValue, THasher}"/>,
/// <see cref="CelerityDictionary{TKey, TValue, THasher}"/> and
/// <see cref="RobinHoodDictionary{TKey, TValue, THasher}"/>.
///
/// Covers BCL <c>Dictionary&lt;,&gt;</c> parity: null source throws
/// <see cref="ArgumentNullException"/>, duplicate keys throw
/// <see cref="ArgumentException"/>, collection sources size the backing
/// storage from their <c>Count</c>, non-collection enumerables also copy
/// correctly, and the out-of-band zero / default-key slot is populated.
/// </summary>
public class IEnumerableConstructorTests
{
    // ──────────────────────────────────────────────────────────────
    //  IntDictionary — source argument validation
    // ──────────────────────────────────────────────────────────────

    [Fact]
    public void IntDictionary_ShouldThrow_WhenSourceIsNull()
    {
        IEnumerable<KeyValuePair<int, string>>? source = null;

        var ex = Assert.Throws<ArgumentNullException>(() =>
            new IntDictionary<string>(source!));

        Assert.Equal("source", ex.ParamName);
    }

    [Fact]
    public void IntDictionary_ShouldThrow_OnDuplicateKeysInSource()
    {
        var source = new[]
        {
            new KeyValuePair<int, string>(1, "one"),
            new KeyValuePair<int, string>(2, "two"),
            new KeyValuePair<int, string>(1, "one-again"),
        };

        var ex = Assert.Throws<ArgumentException>(() => new IntDictionary<string>(source));
        Assert.Contains("1", ex.Message);
    }

    [Fact]
    public void IntDictionary_ShouldStillValidate_LoadFactor_WhenConstructedFromSource()
    {
        var source = new[] { new KeyValuePair<int, int>(1, 1) };

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new IntDictionary<int>(source, loadFactor: 1f));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new IntDictionary<int>(source, loadFactor: 0f));
    }

    // ──────────────────────────────────────────────────────────────
    //  IntDictionary — happy path
    // ──────────────────────────────────────────────────────────────

    [Fact]
    public void IntDictionary_ShouldSupportEmptySource()
    {
        var map = new IntDictionary<string>(Array.Empty<KeyValuePair<int, string>>());

        Assert.Empty(map);
        Assert.False(map.ContainsKey(0));
        Assert.False(map.ContainsKey(1));
    }

    [Fact]
    public void IntDictionary_ShouldCopyAllEntries_FromArraySource()
    {
        var source = new[]
        {
            new KeyValuePair<int, string>(1, "one"),
            new KeyValuePair<int, string>(2, "two"),
            new KeyValuePair<int, string>(3, "three"),
        };

        var map = new IntDictionary<string>(source);

        Assert.Equal(3, map.Count);
        Assert.Equal("one", map[1]);
        Assert.Equal("two", map[2]);
        Assert.Equal("three", map[3]);
    }

    [Fact]
    public void IntDictionary_ShouldCopyAllEntries_FromListSource()
    {
        var source = new List<KeyValuePair<int, int>>
        {
            new(10, 100),
            new(20, 200),
            new(30, 300),
        };

        var map = new IntDictionary<int>(source);

        Assert.Equal(3, map.Count);
        Assert.Equal(100, map[10]);
        Assert.Equal(200, map[20]);
        Assert.Equal(300, map[30]);
    }

    [Fact]
    public void IntDictionary_ShouldCopyAllEntries_FromNonCollectionEnumerable()
    {
        // A deferred sequence is NOT an ICollection<T>, so the ctor's
        // Count-based sizing fast path does not apply and it falls back to
        // the capacity parameter.
        IEnumerable<KeyValuePair<int, string>> NonCollectionSource()
        {
            yield return new KeyValuePair<int, string>(1, "one");
            yield return new KeyValuePair<int, string>(2, "two");
            yield return new KeyValuePair<int, string>(3, "three");
        }

        var map = new IntDictionary<string>(NonCollectionSource());

        Assert.Equal(3, map.Count);
        Assert.Equal("one", map[1]);
        Assert.Equal("two", map[2]);
        Assert.Equal("three", map[3]);
    }

    [Fact]
    public void IntDictionary_ShouldCaptureZeroKey_FromSource()
    {
        var source = new[]
        {
            new KeyValuePair<int, string>(0, "zero"),
            new KeyValuePair<int, string>(1, "one"),
        };

        var map = new IntDictionary<string>(source);

        Assert.Equal(2, map.Count);
        Assert.True(map.ContainsKey(0));
        Assert.Equal("zero", map[0]);
        Assert.Equal("one", map[1]);
    }

    [Fact]
    public void IntDictionary_ShouldDetectDuplicateZeroKey()
    {
        var source = new[]
        {
            new KeyValuePair<int, string>(0, "zero"),
            new KeyValuePair<int, string>(0, "zero-again"),
        };

        Assert.Throws<ArgumentException>(() => new IntDictionary<string>(source));
    }

    [Fact]
    public void IntDictionary_ShouldCopy_LargeSource_WithoutDataLoss()
    {
        var source = Enumerable.Range(1, 500)
            .Select(i => new KeyValuePair<int, int>(i, i * 2))
            .ToArray();

        var map = new IntDictionary<int>(source);

        Assert.Equal(500, map.Count);
        for (int i = 1; i <= 500; i++)
            Assert.Equal(i * 2, map[i]);
    }

    [Fact]
    public void IntDictionary_ShouldBeIndependent_OfSourceAfterConstruction()
    {
        var source = new List<KeyValuePair<int, string>>
        {
            new(1, "one"),
            new(2, "two"),
        };

        var map = new IntDictionary<string>(source);

        // Mutating the source after construction should not affect the map.
        source.Add(new KeyValuePair<int, string>(3, "three"));
        source[0] = new KeyValuePair<int, string>(1, "MUTATED");

        Assert.Equal(2, map.Count);
        Assert.Equal("one", map[1]);
        Assert.False(map.ContainsKey(3));
    }

    [Fact]
    public void IntDictionary_ShouldHonor_Explicit_CapacityLargerThanSourceCount()
    {
        var source = new[] { new KeyValuePair<int, int>(1, 1) };

        // Should not throw and should behave correctly regardless of whether
        // the caller-requested capacity dominates the source count.
        var map = new IntDictionary<int>(source, capacity: 1024);

        Assert.Single(map);
        Assert.Equal(1, map[1]);
    }

    // ──────────────────────────────────────────────────────────────
    //  IntDictionary<TValue, THasher> base class — source ctor
    // ──────────────────────────────────────────────────────────────

    [Fact]
    public void IntDictionary_Generic_ShouldCopyAllEntries_FromSource()
    {
        var source = new[]
        {
            new KeyValuePair<int, string>(10, "ten"),
            new KeyValuePair<int, string>(20, "twenty"),
        };

        var map = new IntDictionary<string, Int32WangNaiveHasher>(source);

        Assert.Equal(2, map.Count);
        Assert.Equal("ten", map[10]);
        Assert.Equal("twenty", map[20]);
    }

    [Fact]
    public void IntDictionary_Generic_ShouldThrow_WhenSourceIsNull()
    {
        IEnumerable<KeyValuePair<int, string>>? source = null;

        var ex = Assert.Throws<ArgumentNullException>(() =>
            new IntDictionary<string, Int32WangNaiveHasher>(source!));

        Assert.Equal("source", ex.ParamName);
    }

    // ──────────────────────────────────────────────────────────────
    //  LongDictionary — source argument validation
    // ──────────────────────────────────────────────────────────────

    [Fact]
    public void LongDictionary_ShouldThrow_WhenSourceIsNull()
    {
        IEnumerable<KeyValuePair<long, string>>? source = null;

        var ex = Assert.Throws<ArgumentNullException>(() =>
            new LongDictionary<string>(source!));

        Assert.Equal("source", ex.ParamName);
    }

    [Fact]
    public void LongDictionary_ShouldThrow_OnDuplicateKeysInSource()
    {
        var source = new[]
        {
            new KeyValuePair<long, string>(1, "one"),
            new KeyValuePair<long, string>(2, "two"),
            new KeyValuePair<long, string>(1, "one-again"),
        };

        var ex = Assert.Throws<ArgumentException>(() => new LongDictionary<string>(source));
        Assert.Contains("1", ex.Message);
    }

    [Fact]
    public void LongDictionary_ShouldStillValidate_LoadFactor_WhenConstructedFromSource()
    {
        var source = new[] { new KeyValuePair<long, int>(1, 1) };

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new LongDictionary<int>(source, loadFactor: 1f));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new LongDictionary<int>(source, loadFactor: 0f));
    }

    // ──────────────────────────────────────────────────────────────
    //  LongDictionary — happy path
    // ──────────────────────────────────────────────────────────────

    [Fact]
    public void LongDictionary_ShouldSupportEmptySource()
    {
        var map = new LongDictionary<string>(Array.Empty<KeyValuePair<long, string>>());

        Assert.Empty(map);
        Assert.False(map.ContainsKey(0L));
        Assert.False(map.ContainsKey(1L));
    }

    [Fact]
    public void LongDictionary_ShouldCopyAllEntries_FromArraySource()
    {
        var source = new[]
        {
            new KeyValuePair<long, string>(1, "one"),
            new KeyValuePair<long, string>(2, "two"),
            new KeyValuePair<long, string>(3, "three"),
        };

        var map = new LongDictionary<string>(source);

        Assert.Equal(3, map.Count);
        Assert.Equal("one", map[1L]);
        Assert.Equal("two", map[2L]);
        Assert.Equal("three", map[3L]);
    }

    [Fact]
    public void LongDictionary_ShouldCopyAllEntries_FromListSource()
    {
        var source = new List<KeyValuePair<long, int>>
        {
            new(10, 100),
            new(20, 200),
            new(30, 300),
        };

        var map = new LongDictionary<int>(source);

        Assert.Equal(3, map.Count);
        Assert.Equal(100, map[10L]);
        Assert.Equal(200, map[20L]);
        Assert.Equal(300, map[30L]);
    }

    [Fact]
    public void LongDictionary_ShouldCopyAllEntries_FromNonCollectionEnumerable()
    {
        // A deferred sequence is NOT an ICollection<T>, so the ctor's
        // Count-based sizing fast path does not apply and it falls back to
        // the capacity parameter.
        IEnumerable<KeyValuePair<long, string>> NonCollectionSource()
        {
            yield return new KeyValuePair<long, string>(1, "one");
            yield return new KeyValuePair<long, string>(2, "two");
            yield return new KeyValuePair<long, string>(3, "three");
        }

        var map = new LongDictionary<string>(NonCollectionSource());

        Assert.Equal(3, map.Count);
        Assert.Equal("one", map[1L]);
        Assert.Equal("two", map[2L]);
        Assert.Equal("three", map[3L]);
    }

    [Fact]
    public void LongDictionary_ShouldCaptureZeroKey_FromSource()
    {
        var source = new[]
        {
            new KeyValuePair<long, string>(0, "zero"),
            new KeyValuePair<long, string>(1, "one"),
        };

        var map = new LongDictionary<string>(source);

        Assert.Equal(2, map.Count);
        Assert.True(map.ContainsKey(0L));
        Assert.Equal("zero", map[0L]);
        Assert.Equal("one", map[1L]);
    }

    [Fact]
    public void LongDictionary_ShouldDetectDuplicateZeroKey()
    {
        var source = new[]
        {
            new KeyValuePair<long, string>(0, "zero"),
            new KeyValuePair<long, string>(0, "zero-again"),
        };

        Assert.Throws<ArgumentException>(() => new LongDictionary<string>(source));
    }

    [Fact]
    public void LongDictionary_ShouldCopy_LargeSource_WithoutDataLoss()
    {
        var source = Enumerable.Range(1, 500)
            .Select(i => new KeyValuePair<long, int>(i, i * 2))
            .ToArray();

        var map = new LongDictionary<int>(source);

        Assert.Equal(500, map.Count);
        for (int i = 1; i <= 500; i++)
            Assert.Equal(i * 2, map[i]);
    }

    [Fact]
    public void LongDictionary_ShouldCapture_ExtremeKeys_FromSource()
    {
        // A signed-64-bit key set the source ctor must copy without 32-bit
        // truncation — including keys that share their low 32 bits.
        var source = new[]
        {
            new KeyValuePair<long, long>(long.MinValue, 1),
            new KeyValuePair<long, long>(-1L, 2),
            new KeyValuePair<long, long>(0L, 3),
            new KeyValuePair<long, long>(int.MaxValue + 1L, 4),
            new KeyValuePair<long, long>(long.MaxValue, 5),
            new KeyValuePair<long, long>(0x1_0000_0001L, 6), // shares low 32 bits with 1L (absent)
        };

        var map = new LongDictionary<long>(source);

        Assert.Equal(6, map.Count);
        Assert.Equal(1, map[long.MinValue]);
        Assert.Equal(2, map[-1L]);
        Assert.Equal(3, map[0L]);
        Assert.Equal(4, map[int.MaxValue + 1L]);
        Assert.Equal(5, map[long.MaxValue]);
        Assert.Equal(6, map[0x1_0000_0001L]);
    }

    [Fact]
    public void LongDictionary_ShouldBeIndependent_OfSourceAfterConstruction()
    {
        var source = new List<KeyValuePair<long, string>>
        {
            new(1, "one"),
            new(2, "two"),
        };

        var map = new LongDictionary<string>(source);

        // Mutating the source after construction should not affect the map.
        source.Add(new KeyValuePair<long, string>(3, "three"));
        source[0] = new KeyValuePair<long, string>(1, "MUTATED");

        Assert.Equal(2, map.Count);
        Assert.Equal("one", map[1L]);
        Assert.False(map.ContainsKey(3L));
    }

    [Fact]
    public void LongDictionary_ShouldHonor_Explicit_CapacityLargerThanSourceCount()
    {
        var source = new[] { new KeyValuePair<long, int>(1, 1) };

        // Should not throw and should behave correctly regardless of whether
        // the caller-requested capacity dominates the source count.
        var map = new LongDictionary<int>(source, capacity: 1024);

        Assert.Single(map);
        Assert.Equal(1, map[1L]);
    }

    // ──────────────────────────────────────────────────────────────
    //  LongDictionary<TValue, THasher> base class — source ctor
    // ──────────────────────────────────────────────────────────────

    [Fact]
    public void LongDictionary_Generic_ShouldCopyAllEntries_FromSource()
    {
        var source = new[]
        {
            new KeyValuePair<long, string>(10, "ten"),
            new KeyValuePair<long, string>(20, "twenty"),
        };

        var map = new LongDictionary<string, Int64WangNaiveHasher>(source);

        Assert.Equal(2, map.Count);
        Assert.Equal("ten", map[10L]);
        Assert.Equal("twenty", map[20L]);
    }

    [Fact]
    public void LongDictionary_Generic_ShouldThrow_WhenSourceIsNull()
    {
        IEnumerable<KeyValuePair<long, string>>? source = null;

        var ex = Assert.Throws<ArgumentNullException>(() =>
            new LongDictionary<string, Int64WangNaiveHasher>(source!));

        Assert.Equal("source", ex.ParamName);
    }

    // ──────────────────────────────────────────────────────────────
    //  CelerityDictionary — source argument validation
    // ──────────────────────────────────────────────────────────────

    [Fact]
    public void CelerityDictionary_ShouldThrow_WhenSourceIsNull()
    {
        IEnumerable<KeyValuePair<int, string>>? source = null;

        var ex = Assert.Throws<ArgumentNullException>(() =>
            new CelerityDictionary<int, string, Int32WangNaiveHasher>(source!));

        Assert.Equal("source", ex.ParamName);
    }

    [Fact]
    public void CelerityDictionary_ShouldThrow_OnDuplicateKeysInSource()
    {
        var source = new[]
        {
            new KeyValuePair<string, int>("a", 1),
            new KeyValuePair<string, int>("b", 2),
            new KeyValuePair<string, int>("a", 3),
        };

        var ex = Assert.Throws<ArgumentException>(() =>
            new CelerityDictionary<string, int, StringFnV1AHasher>(source));
        Assert.Contains("a", ex.Message);
    }

    [Fact]
    public void CelerityDictionary_ShouldStillValidate_LoadFactor_WhenConstructedFromSource()
    {
        var source = new[] { new KeyValuePair<int, int>(1, 1) };

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new CelerityDictionary<int, int, Int32WangNaiveHasher>(source, loadFactor: 1f));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new CelerityDictionary<int, int, Int32WangNaiveHasher>(source, loadFactor: 0f));
    }

    // ──────────────────────────────────────────────────────────────
    //  CelerityDictionary — happy path
    // ──────────────────────────────────────────────────────────────

    [Fact]
    public void CelerityDictionary_ShouldSupportEmptySource()
    {
        var map = new CelerityDictionary<int, string, Int32WangNaiveHasher>(
            Array.Empty<KeyValuePair<int, string>>());

        Assert.Empty(map);
        Assert.False(map.ContainsKey(0));
        Assert.False(map.ContainsKey(1));
    }

    [Fact]
    public void CelerityDictionary_ShouldCopyAllEntries_FromArraySource()
    {
        var source = new[]
        {
            new KeyValuePair<string, int>("alpha", 1),
            new KeyValuePair<string, int>("beta", 2),
            new KeyValuePair<string, int>("gamma", 3),
        };

        var map = new CelerityDictionary<string, int, StringFnV1AHasher>(source);

        Assert.Equal(3, map.Count);
        Assert.Equal(1, map["alpha"]);
        Assert.Equal(2, map["beta"]);
        Assert.Equal(3, map["gamma"]);
    }

    [Fact]
    public void CelerityDictionary_ShouldCopyAllEntries_FromNonCollectionEnumerable()
    {
        IEnumerable<KeyValuePair<int, string>> NonCollectionSource()
        {
            yield return new KeyValuePair<int, string>(1, "one");
            yield return new KeyValuePair<int, string>(2, "two");
            yield return new KeyValuePair<int, string>(3, "three");
        }

        var map = new CelerityDictionary<int, string, Int32WangNaiveHasher>(NonCollectionSource());

        Assert.Equal(3, map.Count);
        Assert.Equal("one", map[1]);
        Assert.Equal("two", map[2]);
        Assert.Equal("three", map[3]);
    }

    [Fact]
    public void CelerityDictionary_ShouldCaptureDefaultIntKey_FromSource()
    {
        var source = new[]
        {
            new KeyValuePair<int, string>(0, "zero"),
            new KeyValuePair<int, string>(1, "one"),
        };

        var map = new CelerityDictionary<int, string, Int32WangNaiveHasher>(source);

        Assert.Equal(2, map.Count);
        Assert.True(map.ContainsKey(0));
        Assert.Equal("zero", map[0]);
        Assert.Equal("one", map[1]);
    }

    [Fact]
    public void CelerityDictionary_ShouldCaptureNullStringKey_FromSource()
    {
        var source = new[]
        {
            new KeyValuePair<string, int>(null!, 0),
            new KeyValuePair<string, int>("one", 1),
            new KeyValuePair<string, int>("two", 2),
        };

        var map = new CelerityDictionary<string, int, StringFnV1AHasher>(source);

        Assert.Equal(3, map.Count);
        Assert.True(map.ContainsKey(null!));
        Assert.Equal(0, map[null!]);
        Assert.Equal(1, map["one"]);
        Assert.Equal(2, map["two"]);
    }

    [Fact]
    public void CelerityDictionary_ShouldDetectDuplicateDefaultKey()
    {
        var source = new[]
        {
            new KeyValuePair<int, string>(0, "zero"),
            new KeyValuePair<int, string>(0, "zero-again"),
        };

        Assert.Throws<ArgumentException>(() =>
            new CelerityDictionary<int, string, Int32WangNaiveHasher>(source));
    }

    [Fact]
    public void CelerityDictionary_ShouldCopy_LargeSource_WithoutDataLoss()
    {
        var source = Enumerable.Range(1, 500)
            .Select(i => new KeyValuePair<string, int>($"key-{i}", i))
            .ToArray();

        var map = new CelerityDictionary<string, int, StringFnV1AHasher>(source);

        Assert.Equal(500, map.Count);
        for (int i = 1; i <= 500; i++)
            Assert.Equal(i, map[$"key-{i}"]);
    }

    [Fact]
    public void CelerityDictionary_ShouldBeIndependent_OfSourceAfterConstruction()
    {
        var source = new List<KeyValuePair<int, string>>
        {
            new(1, "one"),
            new(2, "two"),
        };

        var map = new CelerityDictionary<int, string, Int32WangNaiveHasher>(source);

        source.Add(new KeyValuePair<int, string>(3, "three"));
        source[0] = new KeyValuePair<int, string>(1, "MUTATED");

        Assert.Equal(2, map.Count);
        Assert.Equal("one", map[1]);
        Assert.False(map.ContainsKey(3));
    }

    // ──────────────────────────────────────────────────────────────
    //  RobinHoodDictionary — source argument validation
    // ──────────────────────────────────────────────────────────────

    [Fact]
    public void RobinHoodDictionary_ShouldThrow_WhenSourceIsNull()
    {
        IEnumerable<KeyValuePair<int, string>>? source = null;

        var ex = Assert.Throws<ArgumentNullException>(() =>
            new RobinHoodDictionary<int, string, Int32WangNaiveHasher>(source!));

        Assert.Equal("source", ex.ParamName);
    }

    [Fact]
    public void RobinHoodDictionary_ShouldThrow_OnDuplicateKeysInSource()
    {
        var source = new[]
        {
            new KeyValuePair<string, int>("a", 1),
            new KeyValuePair<string, int>("b", 2),
            new KeyValuePair<string, int>("a", 3),
        };

        var ex = Assert.Throws<ArgumentException>(() =>
            new RobinHoodDictionary<string, int, StringFnV1AHasher>(source));
        Assert.Contains("a", ex.Message);
    }

    [Fact]
    public void RobinHoodDictionary_ShouldStillValidate_LoadFactor_WhenConstructedFromSource()
    {
        var source = new[] { new KeyValuePair<int, int>(1, 1) };

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new RobinHoodDictionary<int, int, Int32WangNaiveHasher>(source, loadFactor: 1f));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new RobinHoodDictionary<int, int, Int32WangNaiveHasher>(source, loadFactor: 0f));
    }

    // ──────────────────────────────────────────────────────────────
    //  RobinHoodDictionary — happy path
    // ──────────────────────────────────────────────────────────────

    [Fact]
    public void RobinHoodDictionary_ShouldSupportEmptySource()
    {
        var map = new RobinHoodDictionary<int, string, Int32WangNaiveHasher>(
            Array.Empty<KeyValuePair<int, string>>());

        Assert.Empty(map);
        Assert.False(map.ContainsKey(0));
        Assert.False(map.ContainsKey(1));
    }

    [Fact]
    public void RobinHoodDictionary_ShouldCopyAllEntries_FromArraySource()
    {
        var source = new[]
        {
            new KeyValuePair<string, int>("alpha", 1),
            new KeyValuePair<string, int>("beta", 2),
            new KeyValuePair<string, int>("gamma", 3),
        };

        var map = new RobinHoodDictionary<string, int, StringFnV1AHasher>(source);

        Assert.Equal(3, map.Count);
        Assert.Equal(1, map["alpha"]);
        Assert.Equal(2, map["beta"]);
        Assert.Equal(3, map["gamma"]);
    }

    [Fact]
    public void RobinHoodDictionary_ShouldCopyAllEntries_FromNonCollectionEnumerable()
    {
        IEnumerable<KeyValuePair<int, string>> NonCollectionSource()
        {
            yield return new KeyValuePair<int, string>(1, "one");
            yield return new KeyValuePair<int, string>(2, "two");
            yield return new KeyValuePair<int, string>(3, "three");
        }

        var map = new RobinHoodDictionary<int, string, Int32WangNaiveHasher>(NonCollectionSource());

        Assert.Equal(3, map.Count);
        Assert.Equal("one", map[1]);
        Assert.Equal("two", map[2]);
        Assert.Equal("three", map[3]);
    }

    [Fact]
    public void RobinHoodDictionary_ShouldCaptureDefaultIntKey_FromSource()
    {
        var source = new[]
        {
            new KeyValuePair<int, string>(0, "zero"),
            new KeyValuePair<int, string>(1, "one"),
        };

        var map = new RobinHoodDictionary<int, string, Int32WangNaiveHasher>(source);

        Assert.Equal(2, map.Count);
        Assert.True(map.ContainsKey(0));
        Assert.Equal("zero", map[0]);
        Assert.Equal("one", map[1]);
    }

    [Fact]
    public void RobinHoodDictionary_ShouldCaptureNullStringKey_FromSource()
    {
        var source = new[]
        {
            new KeyValuePair<string, int>(null!, 0),
            new KeyValuePair<string, int>("one", 1),
            new KeyValuePair<string, int>("two", 2),
        };

        var map = new RobinHoodDictionary<string, int, StringFnV1AHasher>(source);

        Assert.Equal(3, map.Count);
        Assert.True(map.ContainsKey(null!));
        Assert.Equal(0, map[null!]);
        Assert.Equal(1, map["one"]);
        Assert.Equal(2, map["two"]);
    }

    [Fact]
    public void RobinHoodDictionary_ShouldDetectDuplicateDefaultKey()
    {
        var source = new[]
        {
            new KeyValuePair<int, string>(0, "zero"),
            new KeyValuePair<int, string>(0, "zero-again"),
        };

        Assert.Throws<ArgumentException>(() =>
            new RobinHoodDictionary<int, string, Int32WangNaiveHasher>(source));
    }

    [Fact]
    public void RobinHoodDictionary_ShouldCopy_LargeSource_WithoutDataLoss()
    {
        var source = Enumerable.Range(1, 500)
            .Select(i => new KeyValuePair<string, int>($"key-{i}", i))
            .ToArray();

        var map = new RobinHoodDictionary<string, int, StringFnV1AHasher>(source);

        Assert.Equal(500, map.Count);
        for (int i = 1; i <= 500; i++)
            Assert.Equal(i, map[$"key-{i}"]);
    }

    [Fact]
    public void RobinHoodDictionary_ShouldBeIndependent_OfSourceAfterConstruction()
    {
        var source = new List<KeyValuePair<int, string>>
        {
            new(1, "one"),
            new(2, "two"),
        };

        var map = new RobinHoodDictionary<int, string, Int32WangNaiveHasher>(source);

        source.Add(new KeyValuePair<int, string>(3, "three"));
        source[0] = new KeyValuePair<int, string>(1, "MUTATED");

        Assert.Equal(2, map.Count);
        Assert.Equal("one", map[1]);
        Assert.False(map.ContainsKey(3));
    }

    // ──────────────────────────────────────────────────────────────
    //  PooledCelerityDictionary — source ctor (mirror of CelerityDictionary)
    // ──────────────────────────────────────────────────────────────

    [Fact]
    public void PooledCelerityDictionary_ShouldThrow_WhenSourceIsNull()
    {
        IEnumerable<KeyValuePair<int, string>>? source = null;

        var ex = Assert.Throws<ArgumentNullException>(() =>
            new PooledCelerityDictionary<int, string, Int32WangNaiveHasher>(source!));

        Assert.Equal("source", ex.ParamName);
    }

    [Fact]
    public void PooledCelerityDictionary_ShouldThrow_OnDuplicateKeysInSource()
    {
        var source = new[]
        {
            new KeyValuePair<string, int>("a", 1),
            new KeyValuePair<string, int>("b", 2),
            new KeyValuePair<string, int>("a", 3),
        };

        var ex = Assert.Throws<ArgumentException>(() =>
            new PooledCelerityDictionary<string, int, StringFnV1AHasher>(source));
        Assert.Contains("a", ex.Message);
    }

    [Fact]
    public void PooledCelerityDictionary_ShouldStillValidate_LoadFactor_WhenConstructedFromSource()
    {
        var source = new[] { new KeyValuePair<int, int>(1, 1) };

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new PooledCelerityDictionary<int, int, Int32WangNaiveHasher>(source, loadFactor: 1f));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new PooledCelerityDictionary<int, int, Int32WangNaiveHasher>(source, loadFactor: 0f));
    }

    [Fact]
    public void PooledCelerityDictionary_ShouldSupportEmptySource()
    {
        using var map = new PooledCelerityDictionary<int, string, Int32WangNaiveHasher>(
            Array.Empty<KeyValuePair<int, string>>());

        Assert.Empty(map);
        Assert.False(map.ContainsKey(0));
        Assert.False(map.ContainsKey(1));
    }

    [Fact]
    public void PooledCelerityDictionary_ShouldCopyAllEntries_FromArraySource()
    {
        var source = new[]
        {
            new KeyValuePair<string, int>("alpha", 1),
            new KeyValuePair<string, int>("beta", 2),
            new KeyValuePair<string, int>("gamma", 3),
        };

        using var map = new PooledCelerityDictionary<string, int, StringFnV1AHasher>(source);

        Assert.Equal(3, map.Count);
        Assert.Equal(1, map["alpha"]);
        Assert.Equal(2, map["beta"]);
        Assert.Equal(3, map["gamma"]);
    }

    [Fact]
    public void PooledCelerityDictionary_ShouldCopyAllEntries_FromNonCollectionEnumerable()
    {
        IEnumerable<KeyValuePair<int, string>> NonCollectionSource()
        {
            yield return new KeyValuePair<int, string>(1, "one");
            yield return new KeyValuePair<int, string>(2, "two");
            yield return new KeyValuePair<int, string>(3, "three");
        }

        using var map = new PooledCelerityDictionary<int, string, Int32WangNaiveHasher>(NonCollectionSource());

        Assert.Equal(3, map.Count);
        Assert.Equal("one", map[1]);
        Assert.Equal("two", map[2]);
        Assert.Equal("three", map[3]);
    }

    [Fact]
    public void PooledCelerityDictionary_ShouldCaptureDefaultIntKey_FromSource()
    {
        var source = new[]
        {
            new KeyValuePair<int, string>(0, "zero"),
            new KeyValuePair<int, string>(1, "one"),
        };

        using var map = new PooledCelerityDictionary<int, string, Int32WangNaiveHasher>(source);

        Assert.Equal(2, map.Count);
        Assert.True(map.ContainsKey(0));
        Assert.Equal("zero", map[0]);
        Assert.Equal("one", map[1]);
    }

    [Fact]
    public void PooledCelerityDictionary_ShouldCaptureNullStringKey_FromSource()
    {
        var source = new[]
        {
            new KeyValuePair<string, int>(null!, 0),
            new KeyValuePair<string, int>("one", 1),
            new KeyValuePair<string, int>("two", 2),
        };

        using var map = new PooledCelerityDictionary<string, int, StringFnV1AHasher>(source);

        Assert.Equal(3, map.Count);
        Assert.True(map.ContainsKey(null!));
        Assert.Equal(0, map[null!]);
        Assert.Equal(1, map["one"]);
        Assert.Equal(2, map["two"]);
    }

    [Fact]
    public void PooledCelerityDictionary_ShouldDetectDuplicateDefaultKey()
    {
        var source = new[]
        {
            new KeyValuePair<int, string>(0, "zero"),
            new KeyValuePair<int, string>(0, "zero-again"),
        };

        Assert.Throws<ArgumentException>(() =>
            new PooledCelerityDictionary<int, string, Int32WangNaiveHasher>(source));
    }

    [Fact]
    public void PooledCelerityDictionary_ShouldCopy_LargeSource_WithoutDataLoss()
    {
        var source = Enumerable.Range(1, 500)
            .Select(i => new KeyValuePair<string, int>($"key-{i}", i))
            .ToArray();

        using var map = new PooledCelerityDictionary<string, int, StringFnV1AHasher>(source);

        Assert.Equal(500, map.Count);
        for (int i = 1; i <= 500; i++)
            Assert.Equal(i, map[$"key-{i}"]);
    }

    [Fact]
    public void PooledCelerityDictionary_ShouldBeIndependent_OfSourceAfterConstruction()
    {
        var source = new List<KeyValuePair<int, string>>
        {
            new(1, "one"),
            new(2, "two"),
        };

        using var map = new PooledCelerityDictionary<int, string, Int32WangNaiveHasher>(source);

        source.Add(new KeyValuePair<int, string>(3, "three"));
        source[0] = new KeyValuePair<int, string>(1, "MUTATED");

        Assert.Equal(2, map.Count);
        Assert.Equal("one", map[1]);
        Assert.False(map.ContainsKey(3));
    }

    // ──────────────────────────────────────────────────────────────
    //  SwissDictionary — source argument validation
    // ──────────────────────────────────────────────────────────────

    [Fact]
    public void SwissDictionary_ShouldThrow_WhenSourceIsNull()
    {
        IEnumerable<KeyValuePair<int, string>>? source = null;

        var ex = Assert.Throws<ArgumentNullException>(() =>
            new SwissDictionary<int, string, Int32WangNaiveHasher>(source!));

        Assert.Equal("source", ex.ParamName);
    }

    [Fact]
    public void SwissDictionary_ShouldThrow_OnDuplicateKeysInSource()
    {
        var source = new[]
        {
            new KeyValuePair<string, int>("a", 1),
            new KeyValuePair<string, int>("b", 2),
            new KeyValuePair<string, int>("a", 3),
        };

        var ex = Assert.Throws<ArgumentException>(() =>
            new SwissDictionary<string, int, StringFnV1AHasher>(source));
        Assert.Contains("a", ex.Message);
    }

    [Fact]
    public void SwissDictionary_ShouldStillValidate_LoadFactor_WhenConstructedFromSource()
    {
        var source = new[] { new KeyValuePair<int, int>(1, 1) };

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new SwissDictionary<int, int, Int32WangNaiveHasher>(source, loadFactor: 1f));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new SwissDictionary<int, int, Int32WangNaiveHasher>(source, loadFactor: 0f));
    }

    // ──────────────────────────────────────────────────────────────
    //  SwissDictionary — happy path
    // ──────────────────────────────────────────────────────────────

    [Fact]
    public void SwissDictionary_ShouldSupportEmptySource()
    {
        var map = new SwissDictionary<int, string, Int32WangNaiveHasher>(
            Array.Empty<KeyValuePair<int, string>>());

        Assert.Empty(map);
        Assert.False(map.ContainsKey(0));
        Assert.False(map.ContainsKey(1));
    }

    [Fact]
    public void SwissDictionary_ShouldCopyAllEntries_FromArraySource()
    {
        var source = new[]
        {
            new KeyValuePair<string, int>("alpha", 1),
            new KeyValuePair<string, int>("beta", 2),
            new KeyValuePair<string, int>("gamma", 3),
        };

        var map = new SwissDictionary<string, int, StringFnV1AHasher>(source);

        Assert.Equal(3, map.Count);
        Assert.Equal(1, map["alpha"]);
        Assert.Equal(2, map["beta"]);
        Assert.Equal(3, map["gamma"]);
    }

    [Fact]
    public void SwissDictionary_ShouldCopyAllEntries_FromNonCollectionEnumerable()
    {
        IEnumerable<KeyValuePair<int, string>> NonCollectionSource()
        {
            yield return new KeyValuePair<int, string>(1, "one");
            yield return new KeyValuePair<int, string>(2, "two");
            yield return new KeyValuePair<int, string>(3, "three");
        }

        var map = new SwissDictionary<int, string, Int32WangNaiveHasher>(NonCollectionSource());

        Assert.Equal(3, map.Count);
        Assert.Equal("one", map[1]);
        Assert.Equal("two", map[2]);
        Assert.Equal("three", map[3]);
    }

    [Fact]
    public void SwissDictionary_ShouldCaptureDefaultIntKey_FromSource()
    {
        var source = new[]
        {
            new KeyValuePair<int, string>(0, "zero"),
            new KeyValuePair<int, string>(1, "one"),
        };

        var map = new SwissDictionary<int, string, Int32WangNaiveHasher>(source);

        Assert.Equal(2, map.Count);
        Assert.True(map.ContainsKey(0));
        Assert.Equal("zero", map[0]);
        Assert.Equal("one", map[1]);
    }

    [Fact]
    public void SwissDictionary_ShouldCaptureNullStringKey_FromSource()
    {
        var source = new[]
        {
            new KeyValuePair<string, int>(null!, 0),
            new KeyValuePair<string, int>("one", 1),
            new KeyValuePair<string, int>("two", 2),
        };

        var map = new SwissDictionary<string, int, StringFnV1AHasher>(source);

        Assert.Equal(3, map.Count);
        Assert.True(map.ContainsKey(null!));
        Assert.Equal(0, map[null!]);
        Assert.Equal(1, map["one"]);
        Assert.Equal(2, map["two"]);
    }

    [Fact]
    public void SwissDictionary_ShouldDetectDuplicateDefaultKey()
    {
        var source = new[]
        {
            new KeyValuePair<int, string>(0, "zero"),
            new KeyValuePair<int, string>(0, "zero-again"),
        };

        Assert.Throws<ArgumentException>(() =>
            new SwissDictionary<int, string, Int32WangNaiveHasher>(source));
    }

    [Fact]
    public void SwissDictionary_ShouldCopy_LargeSource_WithoutDataLoss()
    {
        var source = Enumerable.Range(1, 500)
            .Select(i => new KeyValuePair<string, int>($"key-{i}", i))
            .ToArray();

        var map = new SwissDictionary<string, int, StringFnV1AHasher>(source);

        Assert.Equal(500, map.Count);
        for (int i = 1; i <= 500; i++)
            Assert.Equal(i, map[$"key-{i}"]);
    }

    [Fact]
    public void SwissDictionary_ShouldBeIndependent_OfSourceAfterConstruction()
    {
        var source = new List<KeyValuePair<int, string>>
        {
            new(1, "one"),
            new(2, "two"),
        };

        var map = new SwissDictionary<int, string, Int32WangNaiveHasher>(source);

        source.Add(new KeyValuePair<int, string>(3, "three"));
        source[0] = new KeyValuePair<int, string>(1, "MUTATED");

        Assert.Equal(2, map.Count);
        Assert.Equal("one", map[1]);
        Assert.False(map.ContainsKey(3));
    }

    // ──────────────────────────────────────────────────────────────
    //  LinkedDictionary — source argument validation
    // ──────────────────────────────────────────────────────────────

    [Fact]
    public void LinkedDictionary_ShouldThrow_WhenSourceIsNull()
    {
        IEnumerable<KeyValuePair<int, string>>? source = null;

        var ex = Assert.Throws<ArgumentNullException>(() =>
            new LinkedDictionary<int, string, Int32WangNaiveHasher>(source!));

        Assert.Equal("source", ex.ParamName);
    }

    [Fact]
    public void LinkedDictionary_ShouldThrow_OnDuplicateKeysInSource()
    {
        var source = new[]
        {
            new KeyValuePair<string, int>("a", 1),
            new KeyValuePair<string, int>("b", 2),
            new KeyValuePair<string, int>("a", 3),
        };

        var ex = Assert.Throws<ArgumentException>(() =>
            new LinkedDictionary<string, int, StringFnV1AHasher>(source));
        Assert.Contains("a", ex.Message);
    }

    [Fact]
    public void LinkedDictionary_ShouldStillValidate_LoadFactor_WhenConstructedFromSource()
    {
        var source = new[] { new KeyValuePair<int, int>(1, 1) };

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new LinkedDictionary<int, int, Int32WangNaiveHasher>(source, loadFactor: 1f));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new LinkedDictionary<int, int, Int32WangNaiveHasher>(source, loadFactor: 0f));
    }

    // ──────────────────────────────────────────────────────────────
    //  LinkedDictionary — happy path
    // ──────────────────────────────────────────────────────────────

    [Fact]
    public void LinkedDictionary_ShouldSupportEmptySource()
    {
        var map = new LinkedDictionary<int, string, Int32WangNaiveHasher>(
            Array.Empty<KeyValuePair<int, string>>());

        Assert.Empty(map);
        Assert.False(map.ContainsKey(0));
        Assert.False(map.ContainsKey(1));
    }

    [Fact]
    public void LinkedDictionary_ShouldCopyAllEntries_FromArraySource()
    {
        var source = new[]
        {
            new KeyValuePair<string, int>("alpha", 1),
            new KeyValuePair<string, int>("beta", 2),
            new KeyValuePair<string, int>("gamma", 3),
        };

        var map = new LinkedDictionary<string, int, StringFnV1AHasher>(source);

        Assert.Equal(3, map.Count);
        Assert.Equal(1, map["alpha"]);
        Assert.Equal(2, map["beta"]);
        Assert.Equal(3, map["gamma"]);
    }

    [Fact]
    public void LinkedDictionary_ShouldCopyAllEntries_FromNonCollectionEnumerable()
    {
        IEnumerable<KeyValuePair<int, string>> NonCollectionSource()
        {
            yield return new KeyValuePair<int, string>(1, "one");
            yield return new KeyValuePair<int, string>(2, "two");
            yield return new KeyValuePair<int, string>(3, "three");
        }

        var map = new LinkedDictionary<int, string, Int32WangNaiveHasher>(NonCollectionSource());

        Assert.Equal(3, map.Count);
        Assert.Equal("one", map[1]);
        Assert.Equal("two", map[2]);
        Assert.Equal("three", map[3]);
    }

    [Fact]
    public void LinkedDictionary_ShouldCaptureDefaultIntKey_FromSource()
    {
        var source = new[]
        {
            new KeyValuePair<int, string>(0, "zero"),
            new KeyValuePair<int, string>(1, "one"),
        };

        var map = new LinkedDictionary<int, string, Int32WangNaiveHasher>(source);

        Assert.Equal(2, map.Count);
        Assert.True(map.ContainsKey(0));
        Assert.Equal("zero", map[0]);
        Assert.Equal("one", map[1]);
    }

    [Fact]
    public void LinkedDictionary_ShouldCaptureNullStringKey_FromSource()
    {
        var source = new[]
        {
            new KeyValuePair<string, int>(null!, 0),
            new KeyValuePair<string, int>("one", 1),
            new KeyValuePair<string, int>("two", 2),
        };

        var map = new LinkedDictionary<string, int, StringFnV1AHasher>(source);

        Assert.Equal(3, map.Count);
        Assert.True(map.ContainsKey(null!));
        Assert.Equal(0, map[null!]);
        Assert.Equal(1, map["one"]);
        Assert.Equal(2, map["two"]);
    }

    [Fact]
    public void LinkedDictionary_ShouldDetectDuplicateDefaultKey()
    {
        var source = new[]
        {
            new KeyValuePair<int, string>(0, "zero"),
            new KeyValuePair<int, string>(0, "zero-again"),
        };

        Assert.Throws<ArgumentException>(() =>
            new LinkedDictionary<int, string, Int32WangNaiveHasher>(source));
    }

    [Fact]
    public void LinkedDictionary_ShouldCopy_LargeSource_WithoutDataLoss()
    {
        var source = Enumerable.Range(1, 500)
            .Select(i => new KeyValuePair<string, int>($"key-{i}", i))
            .ToArray();

        var map = new LinkedDictionary<string, int, StringFnV1AHasher>(source);

        Assert.Equal(500, map.Count);
        for (int i = 1; i <= 500; i++)
            Assert.Equal(i, map[$"key-{i}"]);
    }

    [Fact]
    public void LinkedDictionary_ShouldBeIndependent_OfSourceAfterConstruction()
    {
        var source = new List<KeyValuePair<int, string>>
        {
            new(1, "one"),
            new(2, "two"),
        };

        var map = new LinkedDictionary<int, string, Int32WangNaiveHasher>(source);

        source.Add(new KeyValuePair<int, string>(3, "three"));
        source[0] = new KeyValuePair<int, string>(1, "MUTATED");

        Assert.Equal(2, map.Count);
        Assert.Equal("one", map[1]);
        Assert.False(map.ContainsKey(3));
    }

    // ──────────────────────────────────────────────────────────────
    //  BiDictionary — source argument validation
    // ──────────────────────────────────────────────────────────────

    [Fact]
    public void BiDictionary_ShouldThrow_WhenSourceIsNull()
    {
        IEnumerable<KeyValuePair<int, string>>? source = null;

        var ex = Assert.Throws<ArgumentNullException>(() =>
            new BiDictionary<int, string, Int32WangNaiveHasher, StringFnV1AHasher>(source!));

        Assert.Equal("source", ex.ParamName);
    }

    [Fact]
    public void BiDictionary_ShouldThrow_OnDuplicateKeysInSource()
    {
        var source = new[]
        {
            new KeyValuePair<string, int>("a", 1),
            new KeyValuePair<string, int>("b", 2),
            new KeyValuePair<string, int>("a", 3),
        };

        var ex = Assert.Throws<ArgumentException>(() =>
            new BiDictionary<string, int, StringFnV1AHasher, Int32WangNaiveHasher>(source));
        Assert.Contains("a", ex.Message);
    }

    [Fact]
    public void BiDictionary_ShouldThrow_OnDuplicateValuesInSource()
    {
        // Values are unique too: two keys with one value are rejected like a duplicate key.
        var source = new[]
        {
            new KeyValuePair<string, int>("a", 1),
            new KeyValuePair<string, int>("b", 2),
            new KeyValuePair<string, int>("c", 1),
        };

        var ex = Assert.Throws<ArgumentException>(() =>
            new BiDictionary<string, int, StringFnV1AHasher, Int32WangNaiveHasher>(source));
        Assert.Contains("1", ex.Message);
    }

    [Fact]
    public void BiDictionary_ShouldStillValidate_LoadFactor_WhenConstructedFromSource()
    {
        var source = new[] { new KeyValuePair<int, int>(1, 1) };

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new BiDictionary<int, int, Int32WangNaiveHasher, Int32WangNaiveHasher>(source, loadFactor: 1f));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new BiDictionary<int, int, Int32WangNaiveHasher, Int32WangNaiveHasher>(source, loadFactor: 0f));
    }

    // ──────────────────────────────────────────────────────────────
    //  BiDictionary — happy path
    // ──────────────────────────────────────────────────────────────

    [Fact]
    public void BiDictionary_ShouldSupportEmptySource()
    {
        var map = new BiDictionary<int, string, Int32WangNaiveHasher, StringFnV1AHasher>(
            Array.Empty<KeyValuePair<int, string>>());

        Assert.Empty(map);
        Assert.False(map.ContainsKey(0));
        Assert.False(map.ContainsKey(1));
    }

    [Fact]
    public void BiDictionary_ShouldCopyAllEntries_FromArraySource()
    {
        var source = new[]
        {
            new KeyValuePair<string, int>("alpha", 1),
            new KeyValuePair<string, int>("beta", 2),
            new KeyValuePair<string, int>("gamma", 3),
        };

        var map = new BiDictionary<string, int, StringFnV1AHasher, Int32WangNaiveHasher>(source);

        Assert.Equal(3, map.Count);
        Assert.Equal(1, map["alpha"]);
        Assert.Equal(2, map["beta"]);
        Assert.Equal(3, map["gamma"]);
    }

    [Fact]
    public void BiDictionary_ShouldCopyAllEntries_FromNonCollectionEnumerable()
    {
        IEnumerable<KeyValuePair<int, string>> NonCollectionSource()
        {
            yield return new KeyValuePair<int, string>(1, "one");
            yield return new KeyValuePair<int, string>(2, "two");
            yield return new KeyValuePair<int, string>(3, "three");
        }

        var map = new BiDictionary<int, string, Int32WangNaiveHasher, StringFnV1AHasher>(NonCollectionSource());

        Assert.Equal(3, map.Count);
        Assert.Equal("one", map[1]);
        Assert.Equal("two", map[2]);
        Assert.Equal("three", map[3]);
    }

    [Fact]
    public void BiDictionary_ShouldCaptureDefaultIntKey_FromSource()
    {
        var source = new[]
        {
            new KeyValuePair<int, string>(0, "zero"),
            new KeyValuePair<int, string>(1, "one"),
        };

        var map = new BiDictionary<int, string, Int32WangNaiveHasher, StringFnV1AHasher>(source);

        Assert.Equal(2, map.Count);
        Assert.True(map.ContainsKey(0));
        Assert.Equal("zero", map[0]);
        Assert.Equal("one", map[1]);
    }

    [Fact]
    public void BiDictionary_ShouldCaptureNullStringKey_FromSource()
    {
        var source = new[]
        {
            new KeyValuePair<string, int>(null!, 0),
            new KeyValuePair<string, int>("one", 1),
            new KeyValuePair<string, int>("two", 2),
        };

        var map = new BiDictionary<string, int, StringFnV1AHasher, Int32WangNaiveHasher>(source);

        Assert.Equal(3, map.Count);
        Assert.True(map.ContainsKey(null!));
        Assert.Equal(0, map[null!]);
        Assert.Equal(1, map["one"]);
        Assert.Equal(2, map["two"]);
    }

    [Fact]
    public void BiDictionary_ShouldDetectDuplicateDefaultKey()
    {
        var source = new[]
        {
            new KeyValuePair<int, string>(0, "zero"),
            new KeyValuePair<int, string>(0, "zero-again"),
        };

        Assert.Throws<ArgumentException>(() =>
            new BiDictionary<int, string, Int32WangNaiveHasher, StringFnV1AHasher>(source));
    }

    [Fact]
    public void BiDictionary_ShouldCopy_LargeSource_WithoutDataLoss()
    {
        var source = Enumerable.Range(1, 500)
            .Select(i => new KeyValuePair<string, int>($"key-{i}", i))
            .ToArray();

        var map = new BiDictionary<string, int, StringFnV1AHasher, Int32WangNaiveHasher>(source);

        Assert.Equal(500, map.Count);
        for (int i = 1; i <= 500; i++)
        {
            Assert.Equal(i, map[$"key-{i}"]);
            Assert.Equal($"key-{i}", map.GetKey(i));
        }
    }

    [Fact]
    public void BiDictionary_ShouldBeIndependent_OfSourceAfterConstruction()
    {
        var source = new List<KeyValuePair<int, string>>
        {
            new(1, "one"),
            new(2, "two"),
        };

        var map = new BiDictionary<int, string, Int32WangNaiveHasher, StringFnV1AHasher>(source);

        source.Add(new KeyValuePair<int, string>(3, "three"));
        source[0] = new KeyValuePair<int, string>(1, "MUTATED");

        Assert.Equal(2, map.Count);
        Assert.Equal("one", map[1]);
        Assert.False(map.ContainsKey(3));
    }

    // ──────────────────────────────────────────────────────────────
    //  HashCachingDictionary — source argument validation
    // ──────────────────────────────────────────────────────────────

    [Fact]
    public void HashCachingDictionary_ShouldThrow_WhenSourceIsNull()
    {
        IEnumerable<KeyValuePair<int, string>>? source = null;

        var ex = Assert.Throws<ArgumentNullException>(() =>
            new HashCachingDictionary<int, string, Int32WangNaiveHasher>(source!));

        Assert.Equal("source", ex.ParamName);
    }

    [Fact]
    public void HashCachingDictionary_ShouldThrow_OnDuplicateKeysInSource()
    {
        var source = new[]
        {
            new KeyValuePair<string, int>("a", 1),
            new KeyValuePair<string, int>("b", 2),
            new KeyValuePair<string, int>("a", 3),
        };

        var ex = Assert.Throws<ArgumentException>(() =>
            new HashCachingDictionary<string, int, StringFnV1AHasher>(source));
        Assert.Contains("a", ex.Message);
    }

    [Fact]
    public void HashCachingDictionary_ShouldStillValidate_LoadFactor_WhenConstructedFromSource()
    {
        var source = new[] { new KeyValuePair<int, int>(1, 1) };

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new HashCachingDictionary<int, int, Int32WangNaiveHasher>(source, loadFactor: 1f));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new HashCachingDictionary<int, int, Int32WangNaiveHasher>(source, loadFactor: 0f));
    }

    // ──────────────────────────────────────────────────────────────
    //  HashCachingDictionary — happy path
    // ──────────────────────────────────────────────────────────────

    [Fact]
    public void HashCachingDictionary_ShouldSupportEmptySource()
    {
        var map = new HashCachingDictionary<int, string, Int32WangNaiveHasher>(
            Array.Empty<KeyValuePair<int, string>>());

        Assert.Empty(map);
        Assert.False(map.ContainsKey(0));
        Assert.False(map.ContainsKey(1));
    }

    [Fact]
    public void HashCachingDictionary_ShouldCopyAllEntries_FromArraySource()
    {
        var source = new[]
        {
            new KeyValuePair<string, int>("alpha", 1),
            new KeyValuePair<string, int>("beta", 2),
            new KeyValuePair<string, int>("gamma", 3),
        };

        var map = new HashCachingDictionary<string, int, StringFnV1AHasher>(source);

        Assert.Equal(3, map.Count);
        Assert.Equal(1, map["alpha"]);
        Assert.Equal(2, map["beta"]);
        Assert.Equal(3, map["gamma"]);
    }

    [Fact]
    public void HashCachingDictionary_ShouldCopyAllEntries_FromNonCollectionEnumerable()
    {
        IEnumerable<KeyValuePair<int, string>> NonCollectionSource()
        {
            yield return new KeyValuePair<int, string>(1, "one");
            yield return new KeyValuePair<int, string>(2, "two");
            yield return new KeyValuePair<int, string>(3, "three");
        }

        var map = new HashCachingDictionary<int, string, Int32WangNaiveHasher>(NonCollectionSource());

        Assert.Equal(3, map.Count);
        Assert.Equal("one", map[1]);
        Assert.Equal("two", map[2]);
        Assert.Equal("three", map[3]);
    }

    [Fact]
    public void HashCachingDictionary_ShouldCaptureDefaultIntKey_FromSource()
    {
        var source = new[]
        {
            new KeyValuePair<int, string>(0, "zero"),
            new KeyValuePair<int, string>(1, "one"),
        };

        var map = new HashCachingDictionary<int, string, Int32WangNaiveHasher>(source);

        Assert.Equal(2, map.Count);
        Assert.True(map.ContainsKey(0));
        Assert.Equal("zero", map[0]);
        Assert.Equal("one", map[1]);
    }

    [Fact]
    public void HashCachingDictionary_ShouldCaptureNullStringKey_FromSource()
    {
        var source = new[]
        {
            new KeyValuePair<string, int>(null!, 0),
            new KeyValuePair<string, int>("one", 1),
            new KeyValuePair<string, int>("two", 2),
        };

        var map = new HashCachingDictionary<string, int, StringFnV1AHasher>(source);

        Assert.Equal(3, map.Count);
        Assert.True(map.ContainsKey(null!));
        Assert.Equal(0, map[null!]);
        Assert.Equal(1, map["one"]);
        Assert.Equal(2, map["two"]);
    }

    [Fact]
    public void HashCachingDictionary_ShouldDetectDuplicateDefaultKey()
    {
        var source = new[]
        {
            new KeyValuePair<int, string>(0, "zero"),
            new KeyValuePair<int, string>(0, "zero-again"),
        };

        Assert.Throws<ArgumentException>(() =>
            new HashCachingDictionary<int, string, Int32WangNaiveHasher>(source));
    }

    [Fact]
    public void HashCachingDictionary_ShouldCopy_LargeSource_WithoutDataLoss()
    {
        var source = Enumerable.Range(1, 500)
            .Select(i => new KeyValuePair<string, int>($"key-{i}", i))
            .ToArray();

        var map = new HashCachingDictionary<string, int, StringFnV1AHasher>(source);

        Assert.Equal(500, map.Count);
        for (int i = 1; i <= 500; i++)
            Assert.Equal(i, map[$"key-{i}"]);
    }

    [Fact]
    public void HashCachingDictionary_ShouldBeIndependent_OfSourceAfterConstruction()
    {
        var source = new List<KeyValuePair<int, string>>
        {
            new(1, "one"),
            new(2, "two"),
        };

        var map = new HashCachingDictionary<int, string, Int32WangNaiveHasher>(source);

        source.Add(new KeyValuePair<int, string>(3, "three"));
        source[0] = new KeyValuePair<int, string>(1, "MUTATED");

        Assert.Equal(2, map.Count);
        Assert.Equal("one", map[1]);
        Assert.False(map.ContainsKey(3));
    }

    // ──────────────────────────────────────────────────────────────
    //  Copy from existing Celerity dictionaries
    // ──────────────────────────────────────────────────────────────

    [Fact]
    public void IntDictionary_ShouldCopy_FromAnotherIntDictionary()
    {
        // IntDictionary itself enumerates KeyValuePair<int, TValue?>, so a
        // projection to the non-null KVP shape is required to round-trip.
        var original = new IntDictionary<string>();
        original.Add(0, "zero");
        original.Add(1, "one");
        original.Add(2, "two");

        var copy = new IntDictionary<string>(
            original.Select(kvp => new KeyValuePair<int, string>(kvp.Key, kvp.Value!)));

        Assert.Equal(3, copy.Count);
        Assert.Equal("zero", copy[0]);
        Assert.Equal("one", copy[1]);
        Assert.Equal("two", copy[2]);
    }

    [Fact]
    public void CelerityDictionary_ShouldCopy_FromAnotherCelerityDictionary()
    {
        var original = new CelerityDictionary<string, int, StringFnV1AHasher>();
        original.Add("alpha", 1);
        original.Add("beta", 2);

        var copy = new CelerityDictionary<string, int, StringFnV1AHasher>(
            original.Select(kvp => new KeyValuePair<string, int>(kvp.Key, kvp.Value)));

        Assert.Equal(2, copy.Count);
        Assert.Equal(1, copy["alpha"]);
        Assert.Equal(2, copy["beta"]);
    }

    [Fact]
    public void RobinHoodDictionary_ShouldCopy_FromAnotherRobinHoodDictionary()
    {
        var original = new RobinHoodDictionary<string, int, StringFnV1AHasher>();
        original.Add("alpha", 1);
        original.Add("beta", 2);

        var copy = new RobinHoodDictionary<string, int, StringFnV1AHasher>(
            original.Select(kvp => new KeyValuePair<string, int>(kvp.Key, kvp.Value)));

        Assert.Equal(2, copy.Count);
        Assert.Equal(1, copy["alpha"]);
        Assert.Equal(2, copy["beta"]);
    }

    [Fact]
    public void SwissDictionary_ShouldCopy_FromAnotherSwissDictionary()
    {
        var original = new SwissDictionary<string, int, StringFnV1AHasher>();
        original.Add("alpha", 1);
        original.Add("beta", 2);

        var copy = new SwissDictionary<string, int, StringFnV1AHasher>(
            original.Select(kvp => new KeyValuePair<string, int>(kvp.Key, kvp.Value)));

        Assert.Equal(2, copy.Count);
        Assert.Equal(1, copy["alpha"]);
        Assert.Equal(2, copy["beta"]);
    }

    [Fact]
    public void LinkedDictionary_ShouldCopy_FromAnotherLinkedDictionary()
    {
        var original = new LinkedDictionary<string, int, StringFnV1AHasher>();
        original.Add("alpha", 1);
        original.Add("beta", 2);

        var copy = new LinkedDictionary<string, int, StringFnV1AHasher>(
            original.Select(kvp => new KeyValuePair<string, int>(kvp.Key, kvp.Value)));

        Assert.Equal(2, copy.Count);
        Assert.Equal(1, copy["alpha"]);
        Assert.Equal(2, copy["beta"]);
    }

    [Fact]
    public void BiDictionary_ShouldCopy_FromAnotherBiDictionary()
    {
        var original = new BiDictionary<string, int, StringFnV1AHasher, Int32WangNaiveHasher>();
        original.Add("alpha", 1);
        original.Add("beta", 2);

        var copy = new BiDictionary<string, int, StringFnV1AHasher, Int32WangNaiveHasher>(
            original.Select(kvp => new KeyValuePair<string, int>(kvp.Key, kvp.Value)));

        Assert.Equal(2, copy.Count);
        Assert.Equal(1, copy["alpha"]);
        Assert.Equal(2, copy["beta"]);
    }

    [Fact]
    public void HashCachingDictionary_ShouldCopy_FromAnotherHashCachingDictionary()
    {
        var original = new HashCachingDictionary<string, int, StringFnV1AHasher>();
        original.Add("alpha", 1);
        original.Add("beta", 2);

        var copy = new HashCachingDictionary<string, int, StringFnV1AHasher>(
            original.Select(kvp => new KeyValuePair<string, int>(kvp.Key, kvp.Value)));

        Assert.Equal(2, copy.Count);
        Assert.Equal(1, copy["alpha"]);
        Assert.Equal(2, copy["beta"]);
    }

    [Fact]
    public void LongDictionary_ShouldCopy_FromAnotherLongDictionary()
    {
        // LongDictionary itself enumerates KeyValuePair<long, TValue?>, so a
        // projection to the non-null KVP shape is required to round-trip.
        var original = new LongDictionary<string>();
        original.Add(0L, "zero");
        original.Add(1L, "one");
        original.Add(2L, "two");

        var copy = new LongDictionary<string>(
            original.Select(kvp => new KeyValuePair<long, string>(kvp.Key, kvp.Value!)));

        Assert.Equal(3, copy.Count);
        Assert.Equal("zero", copy[0L]);
        Assert.Equal("one", copy[1L]);
        Assert.Equal("two", copy[2L]);
    }

    // ──────────────────────────────────────────────────────────────
    //  Readonly interface view
    // ──────────────────────────────────────────────────────────────

    [Fact]
    public void IntDictionary_Constructed_FromSource_ShouldFlow_Through_IReadOnlyDictionary()
    {
        var source = new[]
        {
            new KeyValuePair<int, int>(0, 0),
            new KeyValuePair<int, int>(1, 10),
            new KeyValuePair<int, int>(2, 20),
        };

        IReadOnlyDictionary<int, int> view = new IntDictionary<int>(source);

        Assert.Equal(3, view.Count);
        Assert.True(view.ContainsKey(0));
        Assert.Equal(0, view[0]);
        Assert.Equal(10, view[1]);
        Assert.Equal(20, view[2]);
    }

    [Fact]
    public void LongDictionary_Constructed_FromSource_ShouldFlow_Through_IReadOnlyDictionary()
    {
        var source = new[]
        {
            new KeyValuePair<long, int>(0, 0),
            new KeyValuePair<long, int>(1, 10),
            new KeyValuePair<long, int>(2, 20),
        };

        IReadOnlyDictionary<long, int> view = new LongDictionary<int>(source);

        Assert.Equal(3, view.Count);
        Assert.True(view.ContainsKey(0L));
        Assert.Equal(0, view[0L]);
        Assert.Equal(10, view[1L]);
        Assert.Equal(20, view[2L]);
    }

    // ──────────────────────────────────────────────────────────────
    //  FrozenCelerityDictionary — IEnumerable source ctor (its only ctor)
    //  No capacity / loadFactor parameters, so those validations do not apply.
    // ──────────────────────────────────────────────────────────────

    [Fact]
    public void FrozenCelerityDictionary_ShouldThrow_WhenSourceIsNull()
    {
        IEnumerable<KeyValuePair<string, string>>? source = null;

        var ex = Assert.Throws<ArgumentNullException>(() =>
            new FrozenCelerityDictionary<string>(source!));

        Assert.Equal("source", ex.ParamName);
    }

    [Fact]
    public void FrozenCelerityDictionary_ShouldThrow_OnDuplicateKeysInSource()
    {
        var source = new[]
        {
            new KeyValuePair<string, string>("a", "one"),
            new KeyValuePair<string, string>("b", "two"),
            new KeyValuePair<string, string>("a", "dup"),
        };

        Assert.Throws<ArgumentException>(() => new FrozenCelerityDictionary<string>(source));
    }

    [Fact]
    public void FrozenCelerityDictionary_ShouldSupportEmptySource()
    {
        var map = new FrozenCelerityDictionary<string>(
            Array.Empty<KeyValuePair<string, string>>());

        Assert.Empty(map);
        Assert.False(map.ContainsKey("anything"));
    }

    [Fact]
    public void FrozenCelerityDictionary_ShouldCopyAllEntries_FromArraySource()
    {
        var source = new[]
        {
            new KeyValuePair<string, int>("ten", 10),
            new KeyValuePair<string, int>("twenty", 20),
            new KeyValuePair<string, int>("thirty", 30),
        };

        var map = new FrozenCelerityDictionary<int>(source);

        Assert.Equal(3, map.Count);
        Assert.Equal(10, map["ten"]);
        Assert.Equal(20, map["twenty"]);
        Assert.Equal(30, map["thirty"]);
    }

    [Fact]
    public void FrozenCelerityDictionary_ShouldCopyAllEntries_FromNonCollectionEnumerable()
    {
        IEnumerable<KeyValuePair<string, string>> NonCollectionSource()
        {
            yield return new KeyValuePair<string, string>("1", "one");
            yield return new KeyValuePair<string, string>("2", "two");
            yield return new KeyValuePair<string, string>("3", "three");
        }

        var map = new FrozenCelerityDictionary<string>(NonCollectionSource());

        Assert.Equal(3, map.Count);
        Assert.Equal("one", map["1"]);
        Assert.Equal("two", map["2"]);
        Assert.Equal("three", map["3"]);
    }

    [Fact]
    public void FrozenCelerityDictionary_ShouldCaptureNullStringKey_FromSource()
    {
        var source = new[]
        {
            new KeyValuePair<string, string>(null!, "nullval"),
            new KeyValuePair<string, string>("a", "one"),
        };

        var map = new FrozenCelerityDictionary<string>(source);

        Assert.Equal(2, map.Count);
        Assert.True(map.ContainsKey(null!));
        Assert.Equal("nullval", map[null!]);
        Assert.Equal("one", map["a"]);
    }

    [Fact]
    public void FrozenCelerityDictionary_ShouldDetectDuplicateNullKey()
    {
        var source = new[]
        {
            new KeyValuePair<string, string>(null!, "first"),
            new KeyValuePair<string, string>(null!, "again"),
        };

        Assert.Throws<ArgumentException>(() => new FrozenCelerityDictionary<string>(source));
    }

    [Fact]
    public void FrozenCelerityDictionary_ShouldCopy_LargeSource_WithoutDataLoss()
    {
        var source = Enumerable.Range(1, 500)
            .Select(i => new KeyValuePair<string, int>("key-" + i, i * 2))
            .ToArray();

        var map = new FrozenCelerityDictionary<int>(source);

        Assert.Equal(500, map.Count);
        for (int i = 1; i <= 500; i++)
            Assert.Equal(i * 2, map["key-" + i]);
    }

    [Fact]
    public void FrozenCelerityDictionary_ShouldBeIndependent_OfSourceAfterConstruction()
    {
        var source = new List<KeyValuePair<string, string>>
        {
            new("1", "one"),
            new("2", "two"),
        };

        var map = new FrozenCelerityDictionary<string>(source);

        // Mutating the source after construction must not affect the frozen map.
        source.Add(new KeyValuePair<string, string>("3", "three"));
        source[0] = new KeyValuePair<string, string>("1", "MUTATED");

        Assert.Equal(2, map.Count);
        Assert.Equal("one", map["1"]);
        Assert.False(map.ContainsKey("3"));
    }

    [Fact]
    public void FrozenCelerityDictionary_Constructed_FromSource_ShouldFlow_Through_IReadOnlyDictionary()
    {
        var source = new[]
        {
            new KeyValuePair<string, int>("a", 0),
            new KeyValuePair<string, int>("b", 10),
            new KeyValuePair<string, int>("c", 20),
        };

        IReadOnlyDictionary<string, int> view = new FrozenCelerityDictionary<int>(source);

        Assert.Equal(3, view.Count);
        Assert.True(view.ContainsKey("a"));
        Assert.Equal(0, view["a"]);
        Assert.Equal(10, view["b"]);
        Assert.Equal(20, view["c"]);
    }

    // ──────────────────────────────────────────────────────────────
    //  CelerityMultiMap — the IEnumerable<KeyValuePair<,>> constructor.
    //  Shares the null-source / sizing / copy-fidelity invariants with the
    //  dictionaries, but DIFFERS on duplicate keys: a multi-map groups them
    //  rather than throwing, so the duplicate-key-throws assertions do not
    //  apply (the grouping behaviour is asserted instead).
    // ──────────────────────────────────────────────────────────────

    [Fact]
    public void CelerityMultiMap_ShouldThrow_ForNullSource()
    {
        IEnumerable<KeyValuePair<int, string>>? source = null;

        var ex = Assert.Throws<ArgumentNullException>(() =>
            new CelerityMultiMap<int, string, Int32WangNaiveHasher>(source!));

        Assert.Equal("source", ex.ParamName);
    }

    [Fact]
    public void CelerityMultiMap_ShouldGroupDuplicateKeys_InSourceOrder()
    {
        var source = new[]
        {
            new KeyValuePair<string, int>("a", 1),
            new KeyValuePair<string, int>("b", 2),
            new KeyValuePair<string, int>("a", 3),
            new KeyValuePair<string, int>("a", 4),
        };

        var map = new CelerityMultiMap<string, int, StringFnV1AHasher>(source);

        Assert.Equal(2, map.Count);
        Assert.Equal(4, map.ValueCount);
        Assert.Equal(new[] { 1, 3, 4 }, map["a"].ToArray());
        Assert.Equal(new[] { 2 }, map["b"].ToArray());
    }

    [Fact]
    public void CelerityMultiMap_ShouldCopy_FromNonCollectionEnumerable()
    {
        IEnumerable<KeyValuePair<int, string>> NonCollectionSource()
        {
            yield return new KeyValuePair<int, string>(1, "one");
            yield return new KeyValuePair<int, string>(2, "two");
            yield return new KeyValuePair<int, string>(1, "uno");
        }

        var map = new CelerityMultiMap<int, string, Int32WangNaiveHasher>(NonCollectionSource());

        Assert.Equal(2, map.Count);
        Assert.Equal(new[] { "one", "uno" }, map[1].ToArray());
        Assert.Equal(new[] { "two" }, map[2].ToArray());
    }

    [Fact]
    public void CelerityMultiMap_ShouldCaptureNullStringKey_FromSource()
    {
        var source = new[]
        {
            new KeyValuePair<string, string>(null!, "nullval"),
            new KeyValuePair<string, string>(null!, "again"),
            new KeyValuePair<string, string>("a", "one"),
        };

        var map = new CelerityMultiMap<string, string, StringFnV1AHasher>(source);

        Assert.Equal(2, map.Count);
        Assert.True(map.ContainsKey(null!));
        Assert.Equal(new[] { "nullval", "again" }, map[null!].ToArray());
        Assert.Equal(new[] { "one" }, map["a"].ToArray());
    }

    [Fact]
    public void CelerityMultiMap_ShouldCopy_LargeSource_WithoutDataLoss()
    {
        var source = Enumerable.Range(1, 500)
            .Select(i => new KeyValuePair<string, int>("key-" + i, i * 2))
            .ToArray();

        var map = new CelerityMultiMap<string, int, StringFnV1AHasher>(source);

        Assert.Equal(500, map.Count);
        for (int i = 1; i <= 500; i++)
            Assert.Equal(new[] { i * 2 }, map["key-" + i].ToArray());
    }

    [Fact]
    public void CelerityMultiMap_ShouldBeIndependent_OfSourceAfterConstruction()
    {
        var source = new List<KeyValuePair<string, string>>
        {
            new("1", "one"),
            new("2", "two"),
        };

        var map = new CelerityMultiMap<string, string, StringFnV1AHasher>(source);

        source.Add(new KeyValuePair<string, string>("3", "three"));
        source[0] = new KeyValuePair<string, string>("1", "MUTATED");

        Assert.Equal(2, map.Count);
        Assert.Equal(new[] { "one" }, map["1"].ToArray());
        Assert.False(map.ContainsKey("3"));
    }

    [Fact]
    public void CelerityMultiMap_ShouldFlow_Through_ILookup()
    {
        var source = new[]
        {
            new KeyValuePair<string, int>("a", 1),
            new KeyValuePair<string, int>("a", 2),
            new KeyValuePair<string, int>("b", 10),
        };

        ILookup<string, int> view = new CelerityMultiMap<string, int, StringFnV1AHasher>(source);

        Assert.Equal(2, view.Count);
        Assert.True(view.Contains("a"));
        Assert.Equal(new[] { 1, 2 }, view["a"].ToArray());
        Assert.Equal(new[] { 10 }, view["b"].ToArray());
    }

    // ──────────────────────────────────────────────────────────────
    //  SmallDictionary — the IEnumerable<KeyValuePair<,>> constructor.
    //  Shares the null-source / sizing / copy-fidelity / duplicate-key
    //  invariants with the hash dictionaries. It has no loadFactor parameter,
    //  so the loadFactor-validation variant does not apply.
    // ──────────────────────────────────────────────────────────────

    [Fact]
    public void SmallDictionary_ShouldThrow_WhenSourceIsNull()
    {
        IEnumerable<KeyValuePair<int, string>>? source = null;

        var ex = Assert.Throws<ArgumentNullException>(() =>
            new SmallDictionary<int, string>(source!));

        Assert.Equal("source", ex.ParamName);
    }

    [Fact]
    public void SmallDictionary_ShouldThrow_OnDuplicateKeysInSource()
    {
        var source = new[]
        {
            new KeyValuePair<int, string>(1, "one"),
            new KeyValuePair<int, string>(2, "two"),
            new KeyValuePair<int, string>(1, "one-again"),
        };

        var ex = Assert.Throws<ArgumentException>(() => new SmallDictionary<int, string>(source));
        Assert.Contains("1", ex.Message);
    }

    [Fact]
    public void SmallDictionary_ShouldCopyAllEntries_FromArraySource()
    {
        var source = new[]
        {
            new KeyValuePair<int, int>(1, 10),
            new KeyValuePair<int, int>(2, 20),
            new KeyValuePair<int, int>(0, 99), // zero key is an ordinary entry
        };

        var map = new SmallDictionary<int, int>(source);

        Assert.Equal(3, map.Count);
        Assert.Equal(10, map[1]);
        Assert.Equal(20, map[2]);
        Assert.Equal(99, map[0]);
    }

    [Fact]
    public void SmallDictionary_ShouldCopyAllEntries_FromNonCollectionEnumerable()
    {
        IEnumerable<KeyValuePair<int, int>> Source()
        {
            for (int i = 1; i <= 5; i++)
                yield return new KeyValuePair<int, int>(i, i * 10);
        }

        var map = new SmallDictionary<int, int>(Source());

        Assert.Equal(5, map.Count);
        for (int i = 1; i <= 5; i++)
            Assert.Equal(i * 10, map[i]);
    }

    [Fact]
    public void SmallDictionary_ShouldCopy_LargeSource_WithoutDataLoss()
    {
        var source = Enumerable.Range(1, 500)
            .Select(i => new KeyValuePair<int, int>(i, i * 3))
            .ToArray();

        var map = new SmallDictionary<int, int>(source);

        Assert.Equal(500, map.Count);
        for (int i = 1; i <= 500; i++)
            Assert.Equal(i * 3, map[i]);
    }

    // ──────────────────────────────────────────────────────────────
    //  CelerityMultiSet — the IEnumerable<T> counting constructor.
    //  Shares the null-source / sizing / copy-fidelity invariants with the
    //  sets, but DIFFERS on duplicate elements: a multiset counts them rather
    //  than deduplicating, so the duplicate occurrences raise the multiplicity
    //  (the counting behaviour is asserted instead of set-style dedup).
    // ──────────────────────────────────────────────────────────────

    [Fact]
    public void CelerityMultiSet_ShouldThrow_ForNullSource()
    {
        IEnumerable<int>? source = null;

        var ex = Assert.Throws<ArgumentNullException>(() =>
            new CelerityMultiSet<int, Int32WangNaiveHasher>(source!));

        Assert.Equal("source", ex.ParamName);
    }

    [Fact]
    public void CelerityMultiSet_ShouldCountDuplicateElements()
    {
        var source = new[] { "a", "b", "a", "a" };

        var set = new CelerityMultiSet<string, StringFnV1AHasher>(source);

        Assert.Equal(2, set.Count);
        Assert.Equal(4L, set.TotalCount);
        Assert.Equal(3, set["a"]);
        Assert.Equal(1, set["b"]);
    }

    [Fact]
    public void CelerityMultiSet_ShouldCount_FromNonCollectionEnumerable()
    {
        IEnumerable<int> NonCollectionSource()
        {
            yield return 1;
            yield return 2;
            yield return 1;
        }

        var set = new CelerityMultiSet<int, Int32WangNaiveHasher>(NonCollectionSource());

        Assert.Equal(2, set.Count);
        Assert.Equal(2, set[1]);
        Assert.Equal(1, set[2]);
    }

    [Fact]
    public void CelerityMultiSet_ShouldCaptureNullStringElement_FromSource()
    {
        var source = new string?[] { null, null, "a" };

        var set = new CelerityMultiSet<string, StringFnV1AHasher>(source!);

        Assert.Equal(2, set.Count);
        Assert.True(set.Contains(null!));
        Assert.Equal(2, set[null!]);
        Assert.Equal(1, set["a"]);
    }

    [Fact]
    public void CelerityMultiSet_ShouldCount_LargeSource_WithoutDataLoss()
    {
        var source = Enumerable.Range(1, 500).Select(i => "key-" + i).ToArray();

        var set = new CelerityMultiSet<string, StringFnV1AHasher>(source);

        Assert.Equal(500, set.Count);
        for (int i = 1; i <= 500; i++)
            Assert.Equal(1, set["key-" + i]);
    }

    [Fact]
    public void CelerityMultiSet_ShouldBeIndependent_OfSourceAfterConstruction()
    {
        var source = new List<string> { "1", "2" };

        var set = new CelerityMultiSet<string, StringFnV1AHasher>(source);

        source.Add("3");
        source[0] = "MUTATED";

        Assert.Equal(2, set.Count);
        Assert.Equal(1, set["1"]);
        Assert.False(set.Contains("3"));
    }

    // --------------------------------------------------------------
    //  BTreeDictionary - the IEnumerable<KeyValuePair<,>> constructor.
    //  Shares the null-source / copy-fidelity / duplicate-key invariants with
    //  the hash dictionaries. It has neither a capacity nor a loadFactor
    //  parameter (a B-tree grows a node at a time), so the sizing and
    //  loadFactor-validation variants do not apply - but the seeded content,
    //  and its ordering, do.
    // --------------------------------------------------------------

    [Fact]
    public void BTreeDictionary_ShouldThrow_WhenSourceIsNull()
    {
        IEnumerable<KeyValuePair<int, string>>? source = null;

        var ex = Assert.Throws<ArgumentNullException>(() =>
            new BTreeDictionary<int, string>(source!));

        Assert.Equal("source", ex.ParamName);
    }

    [Fact]
    public void BTreeDictionary_ShouldThrow_OnDuplicateKeysInSource()
    {
        var source = new[]
        {
            new KeyValuePair<int, string>(1, "one"),
            new KeyValuePair<int, string>(2, "two"),
            new KeyValuePair<int, string>(1, "one-again"),
        };

        var ex = Assert.Throws<ArgumentException>(() => new BTreeDictionary<int, string>(source));
        Assert.Contains("1", ex.Message);
    }

    [Fact]
    public void BTreeDictionary_ShouldSupportEmptySource()
    {
        var map = new BTreeDictionary<int, string>(Array.Empty<KeyValuePair<int, string>>());

        Assert.Equal(0, map.Count);
        Assert.False(map.ContainsKey(0));
    }

    [Fact]
    public void BTreeDictionary_ShouldCopyAllEntries_FromArraySource_InKeyOrder()
    {
        var source = new[]
        {
            new KeyValuePair<int, int>(2, 20),
            new KeyValuePair<int, int>(1, 10),
            new KeyValuePair<int, int>(0, 99), // zero key is an ordinary entry
        };

        var map = new BTreeDictionary<int, int>(source);

        Assert.Equal(3, map.Count);
        Assert.Equal(new[] { 0, 1, 2 }, map.Select(e => e.Key));
        Assert.Equal(99, map[0]);
        Assert.Equal(10, map[1]);
        Assert.Equal(20, map[2]);
    }

    [Fact]
    public void BTreeDictionary_ShouldCopyAllEntries_FromNonCollectionEnumerableSource()
    {
        // Enumerable.Range is not an ICollection<T>, so this is the uncounted source path - and it is large
        // enough to split nodes while the constructor fills the tree.
        var map = new BTreeDictionary<int, int>(
            Enumerable.Range(0, 500).Reverse().Select(i => new KeyValuePair<int, int>(i, i * 2)));

        Assert.Equal(500, map.Count);
        Assert.Equal(Enumerable.Range(0, 500), map.Select(e => e.Key));
        Assert.Equal(998, map[499]);
    }

    [Fact]
    public void BTreeDictionary_ShouldBeIndependentOfTheSource()
    {
        var source = new List<KeyValuePair<int, int>>
        {
            new KeyValuePair<int, int>(1, 10),
            new KeyValuePair<int, int>(2, 20),
        };

        var map = new BTreeDictionary<int, int>(source);
        source.Clear();

        Assert.Equal(2, map.Count);
        Assert.Equal(10, map[1]);
    }

    // --------------------------------------------------------------
    //  RankedDictionary - the IEnumerable<KeyValuePair<,>> constructor.
    //  Shares the null-source / copy-fidelity / duplicate-key invariants with
    //  the hash dictionaries. It has neither a capacity nor a loadFactor
    //  parameter (its buckets grow and split on their own), so the sizing and
    //  loadFactor-validation variants do not apply - but the seeded content,
    //  and its ordering, do.
    // --------------------------------------------------------------

    [Fact]
    public void RankedDictionary_ShouldThrow_WhenSourceIsNull()
    {
        IEnumerable<KeyValuePair<int, string>>? source = null;

        var ex = Assert.Throws<ArgumentNullException>(() =>
            new RankedDictionary<int, string>(source!));

        Assert.Equal("source", ex.ParamName);
    }

    [Fact]
    public void RankedDictionary_ShouldThrow_OnDuplicateKeysInSource()
    {
        var source = new[]
        {
            new KeyValuePair<int, string>(1, "one"),
            new KeyValuePair<int, string>(2, "two"),
            new KeyValuePair<int, string>(1, "one-again"),
        };

        var ex = Assert.Throws<ArgumentException>(() => new RankedDictionary<int, string>(source));
        Assert.Contains("1", ex.Message);
    }

    [Fact]
    public void RankedDictionary_ShouldSupportEmptySource()
    {
        var map = new RankedDictionary<int, string>(Array.Empty<KeyValuePair<int, string>>());

        Assert.Equal(0, map.Count);
        Assert.False(map.ContainsKey(0));
    }

    [Fact]
    public void RankedDictionary_ShouldCopyAllEntries_FromArraySource_InKeyOrder()
    {
        var source = new[]
        {
            new KeyValuePair<int, int>(2, 20),
            new KeyValuePair<int, int>(1, 10),
            new KeyValuePair<int, int>(0, 99), // zero key is an ordinary entry
        };

        var map = new RankedDictionary<int, int>(source);

        Assert.Equal(3, map.Count);
        Assert.Equal(new[] { 0, 1, 2 }, map.Select(e => e.Key));
        Assert.Equal(99, map[0]);
        Assert.Equal(10, map[1]);
        Assert.Equal(20, map[2]);
    }

    [Fact]
    public void RankedDictionary_ShouldCopyAllEntries_FromNonCollectionEnumerableSource()
    {
        // Enumerable.Range is not an ICollection<T>, so this is the uncounted source path - and it is large
        // enough to split a bucket while the constructor fills the map.
        var map = new RankedDictionary<int, int>(
            Enumerable.Range(0, 500).Reverse().Select(i => new KeyValuePair<int, int>(i, i * 2)));

        Assert.Equal(500, map.Count);
        Assert.Equal(Enumerable.Range(0, 500), map.Select(e => e.Key));
        Assert.Equal(998, map[499]);
    }

    [Fact]
    public void RankedDictionary_ShouldBeIndependentOfTheSource()
    {
        var source = new List<KeyValuePair<int, int>>
        {
            new KeyValuePair<int, int>(1, 10),
            new KeyValuePair<int, int>(2, 20),
        };

        var map = new RankedDictionary<int, int>(source);
        source.Clear();

        Assert.Equal(2, map.Count);
        Assert.Equal(10, map[1]);
    }

    // --------------------------------------------------------------
    //  RangeMap - the IEnumerable<Interval<,>> constructor.
    //  Shares the null-source and source-independence invariants. The
    //  duplicate-key rule does not carry over: the source is a sequence of
    //  assignments, so a later interval overwriting an earlier one is the
    //  documented meaning rather than an error.
    // --------------------------------------------------------------

    [Fact]
    public void RangeMap_ShouldThrow_WhenSourceIsNull()
    {
        IEnumerable<Interval<int, string>>? source = null;

        var ex = Assert.Throws<ArgumentNullException>(() => new RangeMap<int, string>(source!));

        Assert.Equal("source", ex.ParamName);
    }

    [Fact]
    public void RangeMap_ShouldThrow_WhenSourceIsNull_WithAValueComparer()
    {
        IEnumerable<Interval<int, string>>? source = null;

        var alias = Assert.Throws<ArgumentNullException>(
            () => new RangeMap<int, string>(source!, StringComparer.Ordinal));
        var full = Assert.Throws<ArgumentNullException>(
            () => new RangeMap<int, string, DefaultComparer<int>>(source!, default, StringComparer.Ordinal));

        Assert.Equal("source", alias.ParamName);
        Assert.Equal("source", full.ParamName);
    }

    [Fact]
    public void RangeMap_ShouldSupportEmptySource()
    {
        var map = new RangeMap<int, string>(Array.Empty<Interval<int, string>>());

        Assert.Equal(0, map.Count);
        Assert.False(map.ContainsKey(0));
    }

    [Fact]
    public void RangeMap_ShouldLetALaterIntervalOverwriteAnEarlierOne()
    {
        var source = new[]
        {
            new Interval<int, string>(0, 10, "first"),
            new Interval<int, string>(5, 15, "second"),
        };

        var map = new RangeMap<int, string>(source);

        Assert.Equal(2, map.Count);
        Assert.Equal("first", map[4]);
        Assert.Equal("second", map[5]);
    }

    [Fact]
    public void RangeMap_ShouldBeIndependentOfTheSource()
    {
        var source = new List<Interval<int, int>> { new(0, 10, 1), new(20, 30, 2) };

        var map = new RangeMap<int, int>(source);
        source.Clear();

        Assert.Equal(2, map.Count);
        Assert.Equal(1, map[5]);
    }

    // ──────────────────────────────────────────────────────────────
    //  PersistentHashMap — the immutable member of the family
    // ──────────────────────────────────────────────────────────────
    // No capacity or load-factor parameters here: the map sizes itself as a trie, so the "collection source
    // sizes the backing storage" row above has no counterpart. What does carry over is the argument contract
    // — null source, duplicate keys, and the out-of-band zero-key slot.

    [Fact]
    public void PersistentHashMap_ShouldThrow_WhenSourceIsNull()
    {
        IEnumerable<KeyValuePair<int, string>>? source = null;

        var ex = Assert.Throws<ArgumentNullException>(
            () => new PersistentHashMap<int, string, Int32WangNaiveHasher>(source!));

        Assert.Equal("source", ex.ParamName);
    }

    [Fact]
    public void PersistentHashMap_ShouldThrow_OnDuplicateKeysInSource()
    {
        var source = new[]
        {
            new KeyValuePair<int, string>(1, "one"),
            new KeyValuePair<int, string>(1, "uno"),
        };

        Assert.Throws<ArgumentException>(
            () => new PersistentHashMap<int, string, Int32WangNaiveHasher>(source));
    }

    [Fact]
    public void PersistentHashMap_ShouldThrow_OnDuplicateZeroKeysInSource()
    {
        var source = new[]
        {
            new KeyValuePair<int, string>(0, "zero"),
            new KeyValuePair<int, string>(0, "nil"),
        };

        Assert.Throws<ArgumentException>(
            () => new PersistentHashMap<int, string, Int32WangNaiveHasher>(source));
    }

    [Fact]
    public void PersistentHashMap_ShouldCopyAllEntries_FromArraySource_IncludingTheZeroKey()
    {
        var source = new[]
        {
            new KeyValuePair<int, int>(2, 20),
            new KeyValuePair<int, int>(1, 10),
            new KeyValuePair<int, int>(0, 99),
        };

        var map = new PersistentHashMap<int, int, Int32WangNaiveHasher>(source);

        Assert.Equal(3, map.Count);
        Assert.Equal(99, map[0]);
        Assert.Equal(10, map[1]);
        Assert.Equal(20, map[2]);
    }

    [Fact]
    public void PersistentHashMap_ShouldCopyAllEntries_FromNonCollectionEnumerableSource()
    {
        var map = new PersistentHashMap<int, int, Int32WangNaiveHasher>(
            Enumerable.Range(0, 500).Reverse().Select(i => new KeyValuePair<int, int>(i, i * 2)));

        Assert.Equal(500, map.Count);
        Assert.Equal(Enumerable.Range(0, 500), map.Select(e => e.Key).OrderBy(key => key));
        Assert.Equal(998, map[499]);
    }

    [Fact]
    public void PersistentHashMap_ShouldBeIndependentOfTheSource()
    {
        var source = new List<KeyValuePair<int, int>>
        {
            new KeyValuePair<int, int>(1, 10),
            new KeyValuePair<int, int>(2, 20),
        };

        var map = new PersistentHashMap<int, int, Int32WangNaiveHasher>(source);
        source.Clear();

        Assert.Equal(2, map.Count);
        Assert.Equal(10, map[1]);
    }

    // ──────────────────────────────────────────────────────────────
    //  PersistentSortedMap — the immutable sorted member of the family
    // ──────────────────────────────────────────────────────────────
    // The argument contract PersistentHashMap's block pins, minus the out-of-band slot: the zero key is an
    // ordinary inline entry here, so the extra row is that an unsorted source comes out in key order.

    [Fact]
    public void PersistentSortedMap_ShouldThrow_WhenSourceIsNull()
    {
        IEnumerable<KeyValuePair<int, string>>? source = null;

        var ex = Assert.Throws<ArgumentNullException>(
            () => new PersistentSortedMap<int, string, DefaultComparer<int>>(source!));

        Assert.Equal("source", ex.ParamName);
    }

    [Fact]
    public void PersistentSortedMap_ShouldThrow_OnDuplicateKeysInSource()
    {
        var source = new[]
        {
            new KeyValuePair<int, string>(1, "one"),
            new KeyValuePair<int, string>(1, "uno"),
        };

        Assert.Throws<ArgumentException>(
            () => new PersistentSortedMap<int, string, DefaultComparer<int>>(source));
    }

    [Fact]
    public void PersistentSortedMap_ShouldSupportEmptySource()
    {
        var map = new PersistentSortedMap<int, string, DefaultComparer<int>>(
            Array.Empty<KeyValuePair<int, string>>());

        Assert.Equal(0, map.Count);
        Assert.True(map.IsEmpty);
    }

    [Fact]
    public void PersistentSortedMap_ShouldCopyAllEntries_FromArraySource_InKeyOrder()
    {
        var source = new[]
        {
            new KeyValuePair<int, int>(2, 20),
            new KeyValuePair<int, int>(1, 10),
            new KeyValuePair<int, int>(0, 99),
        };

        var map = new PersistentSortedMap<int, int, DefaultComparer<int>>(source);

        Assert.Equal(3, map.Count);
        Assert.Equal(new[] { 0, 1, 2 }, map.Keys.ToArray());
        Assert.Equal(99, map[0]);
        Assert.Equal(20, map[2]);
    }

    [Fact]
    public void PersistentSortedMap_ShouldCopyAllEntries_FromNonCollectionEnumerableSource()
    {
        var map = new PersistentSortedMap<int, int, DefaultComparer<int>>(
            Enumerable.Range(0, 500).Reverse().Select(i => new KeyValuePair<int, int>(i, i * 2)));

        Assert.Equal(500, map.Count);
        Assert.Equal(Enumerable.Range(0, 500), map.Select(e => e.Key));
        Assert.Equal(998, map[499]);
    }

    [Fact]
    public void PersistentSortedMap_ShouldBeIndependentOfTheSource()
    {
        var source = new List<KeyValuePair<int, int>>
        {
            new KeyValuePair<int, int>(1, 10),
            new KeyValuePair<int, int>(2, 20),
        };

        var map = new PersistentSortedMap<int, int, DefaultComparer<int>>(source);
        source.Clear();

        Assert.Equal(2, map.Count);
        Assert.Equal(10, map[1]);
    }

    // ──────────────────────────────────────────────────────────────
    //  FrozenSortedMap — IEnumerable source ctor (its only ctor)
    //  No capacity / loadFactor parameters, and integer keys have no null or default slot, so those validations
    //  do not apply. A duplicate key throws, as it does for Dictionary and FrozenCelerityDictionary.
    // ──────────────────────────────────────────────────────────────

    [Fact]
    public void FrozenSortedMap_ShouldThrow_WhenSourceIsNull()
    {
        IEnumerable<KeyValuePair<int, string>>? source = null;

        var ex = Assert.Throws<ArgumentNullException>(() => new FrozenSortedMap<int, string>(source!));

        Assert.Equal("source", ex.ParamName);
    }

    [Fact]
    public void FrozenSortedMap_ShouldThrow_OnDuplicateKeysInSource()
    {
        var source = new[]
        {
            new KeyValuePair<int, string>(1, "one"),
            new KeyValuePair<int, string>(2, "two"),
            new KeyValuePair<int, string>(1, "dup"),
        };

        Assert.Throws<ArgumentException>(() => new FrozenSortedMap<int, string>(source));
    }

    [Fact]
    public void FrozenSortedMap_ShouldSupportEmptySource()
    {
        var map = new FrozenSortedMap<int, string>(Array.Empty<KeyValuePair<int, string>>());

        Assert.Empty(map);
        Assert.False(map.ContainsKey(0));
    }

    [Fact]
    public void FrozenSortedMap_ShouldCopyAllEntries_FromArraySource()
    {
        var source = new[]
        {
            new KeyValuePair<int, int>(30, 3),
            new KeyValuePair<int, int>(10, 1),
            new KeyValuePair<int, int>(20, 2),
        };

        var map = new FrozenSortedMap<int, int>(source);

        Assert.Equal(3, map.Count);
        Assert.Equal(1, map[10]);
        Assert.Equal(2, map[20]);
        Assert.Equal(3, map[30]);
    }

    [Fact]
    public void FrozenSortedMap_ShouldCopyAllEntries_FromNonCollectionEnumerable()
    {
        IEnumerable<KeyValuePair<long, string>> NonCollectionSource()
        {
            yield return new KeyValuePair<long, string>(3, "three");
            yield return new KeyValuePair<long, string>(1, "one");
            yield return new KeyValuePair<long, string>(2, "two");
        }

        var map = new FrozenSortedMap<long, string>(NonCollectionSource());

        Assert.Equal(3, map.Count);
        Assert.Equal("one", map[1]);
        Assert.Equal("two", map[2]);
        Assert.Equal("three", map[3]);
    }

    // ──────────────────────────────────────────────────────────────
    //  IpPrefixTable — IEnumerable source ctor (its only ctor)
    //  No capacity / loadFactor parameters. A duplicate prefix throws, as a duplicate key does for Dictionary
    //  and FrozenSortedMap. IPNetwork has no null: its default is 0.0.0.0/0, an ordinary prefix.
    // ──────────────────────────────────────────────────────────────

    [Fact]
    public void IpPrefixTable_ShouldThrow_WhenSourceIsNull()
    {
        IEnumerable<KeyValuePair<System.Net.IPNetwork, string>>? source = null;

        var ex = Assert.Throws<ArgumentNullException>(() => new IpPrefixTable<string>(source!));

        Assert.Equal("source", ex.ParamName);
    }

    [Fact]
    public void IpPrefixTable_ShouldThrow_OnDuplicatePrefixesInSource()
    {
        var source = new[]
        {
            new KeyValuePair<System.Net.IPNetwork, string>(System.Net.IPNetwork.Parse("10.0.0.0/8"), "one"),
            new KeyValuePair<System.Net.IPNetwork, string>(System.Net.IPNetwork.Parse("10.0.0.0/16"), "two"),
            new KeyValuePair<System.Net.IPNetwork, string>(System.Net.IPNetwork.Parse("10.0.0.0/8"), "dup"),
        };

        var ex = Assert.Throws<ArgumentException>(() => new IpPrefixTable<string>(source));

        Assert.Equal("source", ex.ParamName);
    }

    [Fact]
    public void IpPrefixTable_ShouldSupportEmptySource()
    {
        var table = new IpPrefixTable<string>(Array.Empty<KeyValuePair<System.Net.IPNetwork, string>>());

        Assert.Empty(table);
        Assert.False(table.TryGetLongestPrefix(System.Net.IPAddress.Loopback, out _));
        Assert.False(table.TryGetLongestPrefix(System.Net.IPAddress.IPv6Loopback, out _));
    }

    [Fact]
    public void IpPrefixTable_ShouldAcceptALazySequence()
    {
        IEnumerable<KeyValuePair<System.Net.IPNetwork, int>> Yield()
        {
            yield return new(System.Net.IPNetwork.Parse("192.168.0.0/16"), 1);
            yield return new(System.Net.IPNetwork.Parse("fe80::/10"), 2);
        }

        var table = new IpPrefixTable<int>(Yield());

        Assert.Equal(2, table.Count);
        Assert.True(table.TryGetLongestPrefix(System.Net.IPAddress.Parse("fe80::1"), out int value));
        Assert.Equal(2, value);
    }
}
