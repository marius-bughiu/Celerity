using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;

namespace Celerity.Collections;

/// <summary>
/// Stops a hash table's mutation when a key's own <c>Equals</c> changed the table while the mutation was looking for
/// the key.
/// </summary>
/// <remarks>
/// <para>
/// The tables index their arrays without bounds checks: a slot is in range because it was masked to the array it was
/// found in. Comparing keys runs the key type's <c>Equals</c>, which can call back into the table and trim, grow or
/// clear it. The slot found is then a slot of arrays the table may no longer use, and writing to the current ones
/// there could land past their end.
/// </para>
/// <para>
/// So each operation hashes the key first, and only then reads the arrays and the version. A lookup that returns a
/// value reads it from the array it captured at that point. A mutation compares the version again once it has found
/// its slot, and throws if it moved. The tables that rent their arrays do both in every lookup, because an array the
/// table has returned to the pool may already belong to someone else.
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
