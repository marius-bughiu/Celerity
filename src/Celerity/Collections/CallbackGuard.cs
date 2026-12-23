using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;

namespace Celerity.Collections;

/// <summary>
/// Stops a hash table's operation when a callback it made, to the hasher or to a key's <c>Equals</c>, changed the table.
/// </summary>
/// <remarks>
/// <para>
/// The tables index their arrays without bounds checks: a slot is in range because it was masked to the array it was
/// found in. Comparing keys runs the key type's <c>Equals</c>, which can call back into the table and trim, grow or
/// clear it. The slot found is then a slot of arrays the table may no longer use, and using it on the current ones
/// could reach past their end.
/// </para>
/// <para>
/// So each operation hashes the key first, and only then reads the version and the arrays. It compares the version once
/// it has found its slot, and also after each key that did not match, because an <c>Equals</c> that kept moving entries
/// ahead of the search could make it go on forever. It throws if the version moved. The rebuild and the removal shift
/// hash stored keys while they move entries, so they compare it after each hash.
/// </para>
/// <para>
/// The tables that rent their arrays need this most: an array the table has returned to the pool may already belong to
/// someone else, who may have filled it.
/// </para>
/// </remarks>
internal static class CallbackGuard
{
    /// <summary>
    /// Whether comparing two <typeparamref name="T"/> values may run code outside the framework. <c>false</c> only for
    /// the built-in numbers, <see cref="char"/> and <see cref="Guid"/>, whose comparison the JIT knows; a JIT-time
    /// constant, so tables keyed by those compile without the checks.
    /// </summary>
    /// <typeparam name="T">The stored element or key type.</typeparam>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool MayCallBack<T>()
    {
        // Vector128 supports exactly the primitive integers, float and double.
        return !(Vector128<T>.IsSupported || typeof(T) == typeof(char) || typeof(T) == typeof(Guid));
    }

    /// <summary>
    /// Throws if the table's version moved while keys of type <typeparamref name="T"/> were being compared.
    /// </summary>
    /// <typeparam name="T">The stored element or key type.</typeparam>
    /// <param name="before">The version read after hashing the key and before comparing it.</param>
    /// <param name="now">The version now.</param>
    /// <exception cref="InvalidOperationException">The versions differ.</exception>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void ThrowIfModified<T>(int before, int now)
    {
        if (MayCallBack<T>() && before != now)
            ThrowModified();
    }

    /// <summary>Throws the exception for a table that its own callback changed.</summary>
    /// <exception cref="InvalidOperationException">Always.</exception>
    [DoesNotReturn]
    internal static void ThrowModified() =>
        throw new InvalidOperationException("The collection was modified by its own hasher, or by a key's Equals.");
}
