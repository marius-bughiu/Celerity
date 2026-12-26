using Celerity.Collections;
using Celerity.Hashing;
using static Celerity.Tests.Collections.ReentrantCallbackHarness;

namespace Celerity.Tests.Collections;

/// <summary>
/// <see cref="BiDictionary{TKey, TValue, TKeyHasher, TValueHasher}"/> when a hasher, or the <c>Equals</c> of a key or a
/// value, changes it (#763). It could store a key twice, return another key's value, map two keys to one value, or throw
/// <see cref="IndexOutOfRangeException"/>. Re-pointing a key counts as a change here, because it moves the entry on the
/// value side, although it leaves live enumerators valid.
/// </summary>
public class BiDictionaryReentrantCallbackTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CallbackThatChangesTheDictionary_ClassKeys(bool full)
    {
        Assert.True(Run(() => Create<ClassKey, OneChainHasher<ClassKey>>(full), true) > 0);
        Assert.True(Run(() => Create<ClassKey, SpreadHasher<ClassKey>>(full), true) > 0);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CallbackThatChangesTheDictionary_StructKeys(bool full)
    {
        Assert.True(Run(() => Create<StructKey, OneChainHasher<StructKey>>(full), false) > 0);
        Assert.True(Run(() => Create<StructKey, SpreadHasher<StructKey>>(full), false) > 0);
    }

    // The entry that fills a removal's hole is hashed key first. If that clears the dictionary, its value is a default
    // one, which must not be compared: this type's Equals cannot take it.
    [Fact]
    public void Remove_HasherOfTheMovedKeyClears_DoesNotCompareAClearedValue()
    {
        var d = new BiDictionary<ClassKey, Wrapper, ArmedHasher, WrapperHasher>();
        d.Add(new ClassKey(1), new Wrapper("a"));
        d.Add(new ClassKey(2), new Wrapper("b"));

        ArmedHasher.OnHash = (2, d.Clear);
        try
        {
            Assert.Throws<InvalidOperationException>(() => d.Remove(new ClassKey(1)));
        }
        finally
        {
            ArmedHasher.OnHash = default;
        }

        Assert.Empty(d);
        Assert.False(d.ContainsKey(new ClassKey(2)));
    }

    private readonly struct Wrapper(string text) : IEquatable<Wrapper>
    {
        private readonly string _text = text;

        public bool Equals(Wrapper other) => _text.Equals(other._text);

        public override bool Equals(object? obj) => obj is Wrapper other && Equals(other);

        public override int GetHashCode() => _text.Length;
    }

    private struct WrapperHasher : IHashProvider<Wrapper>
    {
        public int Hash(Wrapper value) => value.GetHashCode();
    }

    // Runs an action when it hashes the key with a given id.
    private struct ArmedHasher : IHashProvider<ClassKey>
    {
        [ThreadStatic]
        public static (int Id, Action Run) OnHash;

        public int Hash(ClassKey key)
        {
            if (OnHash.Run is { } run && OnHash.Id == key.Id)
            {
                OnHash = default;
                run();
            }
            return key.Id;
        }
    }

    private static Subject Create<T, THasher>(bool full)
        where T : IKey<T>
        where THasher : struct, IHashProvider<T>
    {
        // Key n maps to value 10n. When full, there is no room for another entry, so an add grows the table.
        var d = new BiDictionary<T, T, THasher, THasher>();
        for (int id = 1; id <= 4; id++)
            d.Add(T.Create(id), T.Create(id * 10));
        if (full)
            d.TrimExcess();

        var pairs = (ICollection<KeyValuePair<T, T>>)d;
        var operations = new List<(string, Func<object?>)>();
        foreach ((int k, int v) in new[] { (1, 10), (1, 40), (3, 90), (4, 10), (50, 90), (50, 20) })
        {
            T key = T.Create(k);
            T value = T.Create(v);
            var pair = new KeyValuePair<T, T>(key, value);
            operations.Add(($"this[{k}] = {v}", () => { d[key] = value; return null; }));
            operations.Add(($"Add({k}, {v})", () => { d.Add(key, value); return null; }));
            operations.Add(($"TryAdd({k}, {v})", () => d.TryAdd(key, value)));
            operations.Add(($"ForceSet({k}, {v})", () => d.ForceSet(key, value)));
            operations.Add(($"pair Contains({k}, {v})", () => pairs.Contains(pair)));
            operations.Add(($"pair Remove({k}, {v})", () => pairs.Remove(pair)));
        }

        foreach (int id in new[] { 1, 3, 4, 50 })
        {
            T key = T.Create(id);
            T value = T.Create(id * 10);
            operations.Add(($"this[{id}]", () => d[key]));
            operations.Add(($"TryGetValue({id})", () => (d.TryGetValue(key, out T? v), v)));
            operations.Add(($"ContainsKey({id})", () => d.ContainsKey(key)));
            operations.Add(($"Remove({id})", () => (d.Remove(key, out T? v), v)));
            operations.Add(($"GetKey({id}0)", () => d.GetKey(value)));
            operations.Add(($"TryGetKey({id}0)", () => (d.TryGetKey(value, out T? k), k)));
            operations.Add(($"ContainsValue({id}0)", () => d.ContainsValue(value)));
            operations.Add(($"RemoveValue({id}0)", () => (d.RemoveValue(value, out T? k), k)));
        }

        operations.Add(("EnsureCapacity(100)", () => d.EnsureCapacity(100)));
        operations.Add(("TrimExcess()", () => { d.TrimExcess(); return null; }));

        return new Subject(
            () => $"{d.Count}/{d.EnsureCapacity(0)}: "
                + string.Join(", ", d.Select(p => $"{p.Key}={p.Value} {d[p.Key]} {d.GetKey(p.Value)}").ToArray()),
            () =>
            {
                for (int id = 70; id < 80; id++)
                    d.TryAdd(T.Create(id), T.Create(id * 10));
            },
            [.. operations],
            [
                ("add 50", true, () => d.TryAdd(T.Create(50), T.Create(500))),
                ("add 60 -> 90", true, () => d.TryAdd(T.Create(60), T.Create(90))),
                ("remove 1", true, () => d.Remove(T.Create(1))),
                ("replace 3 by 60", true, () => { d.Remove(T.Create(3)); d.Add(T.Create(60), T.Create(600)); }),
                ("point 1 at 90", true, () => d[T.Create(1)] = T.Create(90)),
                ("point 3 at 330", true, () => d[T.Create(3)] = T.Create(330)),
                ("swap", true, () => d.ForceSet(T.Create(1), T.Create(40))),
                ("clear", true, d.Clear),
                ("clear and trim", true, () => { d.Clear(); d.TrimExcess(); }),
                ("grow", true, () => d.EnsureCapacity(200)),
                ("trim", !full, d.TrimExcess),
                ("look up 1", false, () => d.ContainsKey(T.Create(1))),
                ("set 3 to what it is", false, () => d[T.Create(3)] = T.Create(30)),
            ]);
    }
}
