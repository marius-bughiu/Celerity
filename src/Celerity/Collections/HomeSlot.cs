using System.Runtime.CompilerServices;
using Celerity.Hashing;

namespace Celerity.Collections;

/// <summary>
/// Chooses the slot where the <c>Int</c> and <c>Long</c> tables start to probe for a key.
/// </summary>
/// <remarks>
/// <para>
/// The built-in hashers of those tables, <see cref="Int32WangNaiveHasher"/> and
/// <see cref="Int64WangNaiveHasher"/>, leave small integers as they are. Masking such a hash puts sequential ids in one
/// solid run, which a miss walks to its end, and puts ids packed as <c>tenant &lt;&lt; 16 | local</c> on top of each
/// other. So their hash codes are spread first. Any other hasher was named by the caller, and its hash code is masked as
/// it is: a hasher that mixes needs no help, and <see cref="Int32IdentityHasher"/> asks for the direct layout.
/// </para>
/// <para>
/// The spreading belongs to the table and not to the hashers, whose hash codes are public behaviour.
/// </para>
/// </remarks>
internal static class HomeSlot
{
    // The first multiplier of the SplitMix64 finalizer. Of the constants tried it had the shortest runs on sequential ids
    // across table sizes from 2^6 to 2^22.
    private const ulong SpreadMultiplier = 0xBF58476D1CE4E5B9UL;

    /// <summary>Returns the first slot to probe, in <c>[0, mask]</c>.</summary>
    /// <param name="hash">The key's hash code from <typeparamref name="THasher"/>.</param>
    /// <param name="mask">The table size minus one. The size is a power of two.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int Of<THasher>(int hash, int mask)
        where THasher : struct
    {
        // Both tests are constants to the JIT, because THasher is a struct.
        if (typeof(THasher) == typeof(Int32WangNaiveHasher) || typeof(THasher) == typeof(Int64WangNaiveHasher))
        {
            // Take the slot from the low end of the upper half, not from the top bits. With the top bits, the enumeration
            // order of one table is the slot order of every other, so copying a table into one that grows as it fills
            // would crowd each new key behind all the earlier ones.
            hash = (int)(((uint)hash * SpreadMultiplier) >> 32);
        }

        return hash & mask;
    }
}
