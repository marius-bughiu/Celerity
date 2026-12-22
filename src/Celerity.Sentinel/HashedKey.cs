using System.Diagnostics.CodeAnalysis;

namespace Celerity.Sentinel;

/// <summary>
/// A key and the hash its tracker computed for it. The offender sketch takes this in place of the key, so that it does
/// not hash the key again.
/// </summary>
/// <typeparam name="TKey">The observed key type.</typeparam>
internal readonly struct HashedKey<TKey> : IEquatable<HashedKey<TKey>>
{
    public readonly TKey Key;
    public readonly ulong Hash;

    public HashedKey(TKey key, ulong hash)
    {
        Key = key;
        Hash = hash;
    }

    // The hashes first: they differ for almost every pair of distinct keys, and cost less than the key's Equals.
    public bool Equals(HashedKey<TKey> other) =>
        Hash == other.Hash && EqualityComparer<TKey>.Default.Equals(Key, other.Key);
}

/// <summary>The hasher of a sketch over <see cref="HashedKey{TKey}"/>: it returns the hash the key carries.</summary>
/// <typeparam name="TKey">The observed key type.</typeparam>
internal readonly struct HashedKeyHasher<TKey> : IHashProvider<HashedKey<TKey>>
{
    public int Hash(HashedKey<TKey> key) => (int)key.Hash;
}

/// <summary>The hasher of a sketch that is fed 64-bit hashes instead of keys: it returns them as they are.</summary>
internal readonly struct PrecomputedHash : IHashProvider<ulong>, IHashProvider64<ulong>
{
    [ExcludeFromCodeCoverage(Justification = "Required by IHashProvider<T>, but every sketch that uses this hasher prefers Hash64.")]
    public int Hash(ulong hash) => (int)hash;

    public ulong Hash64(ulong hash) => hash;
}
