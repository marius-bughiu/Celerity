using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;

namespace Celerity.Collections;

/// <summary>
/// Stops a hash table's operation when a callback it made, to the hasher or to the <c>Equals</c> of a key or value,
/// changed the table.
/// </summary>
/// <remarks>
/// <para>
/// The tables index their arrays without bounds checks: a slot is in range because it was masked to the array it was
/// found in. Comparing keys runs the key type's <c>Equals</c>, which can call back into the table and trim, grow or
/// clear it. The slot found is then a slot of arrays the table may no longer use, and using it on the current ones
/// could reach past their end.
/// </para>
/// <para>
/// So each search hashes the key first, and only then reads the arrays and the version. It compares the version once
/// it has found its slot, and also after each key that did not match, because an <c>Equals</c> that kept moving entries
/// ahead of the search could make it go on forever. It throws if the version moved. A search that ends at a vacant slot
/// compares the version there only if it asked a key's <c>Equals</c> whether the slot is vacant. For a value type,
/// <see cref="EmptySlot.Is{T}"/> does; a reference it tests for <c>null</c>, and the tables that keep a hash or a tag
/// per slot look at that. The rebuild and the removal shift hash stored keys while they move entries, so they compare
/// it after each hash.
/// </para>
/// <para>
/// The tables that rent their arrays need this most: an array the table has returned to the pool may already belong to
/// someone else, who may have filled it.
/// </para>
/// <para>
/// The linked and small collections and the intern table use an index found in one array on another only with a bounds
/// check, so they stay inside their arrays. But a change can make a linked table's links lead in a circle, where a search
/// never ends, and it can leave any of them with a wrong count, or with a key that is stored twice or cannot be found. The
/// scan of a small collection ends whatever the comparisons do, so for class keys it compares the version only at its end.
/// For struct keys it does so after each comparison: an <c>Equals</c> that removes a key leaves a default one behind, and
/// the next <c>Equals</c> may not work on that.
/// </para>
/// <para>
/// Most searches hash the key themselves, and all of them write the comparison out instead of calling
/// <see cref="ThrowIfModified"/>. Both are for speed. The JIT inlines a lookup into its caller's loop one call at a
/// time, in the order they are written, until the loop's inlining budget is spent, and a string hasher alone can spend
/// it. What comes after the hash then stays a call: the search itself, if the key were hashed in front of it, or a
/// helper for the check, once for every key compared. Keys whose <c>Equals</c> the JIT inlines, such as the built-in
/// numbers, are spared the comparison without a helper: the JIT sees that the search changes nothing, and drops it.
/// </para>
/// </remarks>
internal static class CallbackGuard
{
    /// <summary>
    /// Whether comparing two <typeparamref name="T"/> values may run code outside the framework. <c>false</c> only for
    /// the built-in numbers, <see cref="char"/> and <see cref="Guid"/>, whose comparison the JIT knows. It is a JIT-time
    /// constant, so a check behind it costs those nothing even after a loop that writes to the table, where the JIT
    /// cannot see that the version is still the same.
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
        throw new InvalidOperationException("The collection was modified by its own hasher, or by the Equals of a key or value.");
}
