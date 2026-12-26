using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;

namespace Celerity.Collections;

/// <summary>
/// The open-addressed collections mark a vacant slot by leaving it at <c>default(T)</c>. This is the
/// single place that asks "is this slot vacant?", written so the question costs nothing for a
/// reference-type element.
/// </summary>
/// <remarks>
/// <para>
/// The naive spelling is <c>EqualityComparer&lt;T&gt;.Default.Equals(slot, default(T))</c>. For a
/// value-type <c>T</c> the JIT's <see cref="EqualityComparer{T}"/> intrinsic
/// devirtualizes and inlines that, so it is already free. For a <b>reference</b> type it is not: the
/// collection JITs as a <c>__Canon</c>-shared body and the call stays a real interface dispatch — one
/// virtual call per probe iteration, to ask whether a reference is <c>null</c>.
/// </para>
/// <para>
/// <c>typeof(T).IsValueType</c> is a JIT-time constant (<c>__Canon</c> only ever stands in for a
/// reference type), so exactly one arm below is compiled into each instantiation: value types keep the
/// intrinsic comparison, reference types get a plain null test. This mirrors Guiding Principle #2 —
/// the same reason the hashers are structs passed as generic constraints. On .NET 8 and 9 a
/// <see cref="Guid"/> is compared with zero directly, for a reason given at the method that does it.
/// </para>
/// <para>
/// The substitution is exact, not an approximation. Every <see cref="EqualityComparer{T}"/> the runtime
/// supplies for a reference type answers a <c>null</c> right-hand side structurally, before it consults
/// the element's own <c>Equals</c> — so <c>Equals(x, null)</c> is <c>true</c> exactly when <c>x</c> is
/// <c>null</c>, even for an element type whose <c>Equals</c> claims equality with everything.
/// <c>ReferenceKeyProbeTests</c> pins that.
/// </para>
/// </remarks>
internal static class EmptySlot
{
    /// <summary>
    /// Returns <c>true</c> when <paramref name="value"/> is <c>default(T)</c> — i.e. the slot is vacant,
    /// or (on the out-of-band default-key paths) the element <i>is</i> the sentinel and cannot be stored
    /// in the table.
    /// </summary>
    /// <typeparam name="T">The stored element or key type.</typeparam>
    /// <param name="value">The slot contents to test.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool Is<T>(T? value)
    {
        // In two methods because the JIT counts all of an inlined method against its budget for the caller, the part
        // that this T never runs included.
        return typeof(T).IsValueType ? IsDefault(value) : value is null;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsDefault<T>(T? value)
    {
#if !NET10_0_OR_GREATER
        if (typeof(T) == typeof(Guid))
            return IsEmptyGuid(value);
#endif

        return EqualityComparer<T>.Default.Equals(value, default);
    }

#if !NET10_0_OR_GREATER
    // Guid.Equals gives the same answer, but three calls deep. A lookup asks twice, and in a caller that does little
    // else that alone spends most of what the JITs of .NET 8 and 9 will inline: comparing the keys would stay a call.
    // The JIT of .NET 10 inlines more, and does better with Guid.Equals.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsEmptyGuid<T>(T? value) =>
        Vector128.LoadUnsafe(ref Unsafe.As<T?, ulong>(ref value)) == Vector128<ulong>.Zero;
#endif

    /// <summary>
    /// <see cref="Is{T}"/> for a pooled table, which has a single vacant slot left once it is disposed.
    /// </summary>
    /// <remarks>
    /// A hasher can dispose the table in the middle of a call, and the search that follows must stop at that slot. A
    /// value type's own <c>Equals</c> is therefore not asked about it: it might say that the slot is not vacant, and
    /// the search would take it for an element's.
    /// </remarks>
    /// <typeparam name="T">The stored element or key type.</typeparam>
    /// <param name="slot">The slot contents to test.</param>
    /// <param name="disposed">Whether the table has been disposed.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool IsOrDisposed<T>(T? slot, bool disposed)
    {
        // In two methods for the reason given in Is.
        return typeof(T).IsValueType ? IsValueOrDisposed(slot, disposed) : slot is null;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsValueOrDisposed<T>(T? slot, bool disposed)
    {
        // These compare as the runtime does, so they are spared the test. The types are written out because the answer
        // of CallbackGuard.MayCallBack comes too late for the JIT to compile the comparison into a plain branch.
        if (Vector128<T>.IsSupported || typeof(T) == typeof(char) || typeof(T) == typeof(Guid))
            return Is(slot);

        return disposed || Is(slot);
    }

    /// <summary>
    /// Returns <c>true</c> when <paramref name="slot"/> holds <c>default(T)</c> bit for bit. Unlike
    /// <see cref="Is{T}"/>, it runs none of the element type's code.
    /// </summary>
    /// <remarks>
    /// <para>
    /// For a value type, <see cref="Is{T}"/> asks the type's own <c>Equals</c>, which can throw. A growing add
    /// looks for its slot in the grown table with this instead: by then the table has published its new arrays,
    /// and nothing that can throw may run. It can also call back into the table (see <see cref="CallbackGuard"/>), so
    /// the rebuilds, the Robin Hood insert and shift, the enumerators, and <c>ContainsValue</c> test slots with this
    /// too.
    /// </para>
    /// <para>
    /// There the two agree. The arrays start zeroed, freshly allocated or cleared when rented, and a slot is written
    /// only to fill it, or to clear it to <c>default(T)</c>, so every vacant slot is all zero bits. A filled slot holds
    /// an element the table found not equal to <c>default(T)</c>, which it keeps out of band, so its bits are not
    /// all zero: an element whose bits are all zero is <c>default(T)</c> itself, which <see cref="Is{T}"/>
    /// already needs the element's <c>Equals</c> to find equal to itself.
    /// </para>
    /// </remarks>
    /// <typeparam name="T">The stored element or key type.</typeparam>
    /// <param name="slot">The slot to test.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool IsZeroed<T>(ref T? slot)
    {
        // In two methods for the reason given in Is.
        return typeof(T).IsValueType ? IsValueZeroed(ref slot) : slot is null;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsValueZeroed<T>(ref T? slot)
    {
        // The JIT knows the size, so it compiles only the one test that fits.
        ref byte bits = ref Unsafe.As<T?, byte>(ref slot);
        if (Unsafe.SizeOf<T>() == sizeof(uint))
            return ReadAt<uint>(ref bits, 0) == 0;
        if (Unsafe.SizeOf<T>() == sizeof(ulong))
            return ReadAt<ulong>(ref bits, 0) == 0;

        return AreZeroed(ref bits, Unsafe.SizeOf<T>());
    }

    // IsValueZeroed for the other sizes. Where the size is no multiple of a word's, the last word read overlaps the one
    // before it.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool AreZeroed(ref byte bits, int size)
    {
        if (size == sizeof(byte))
            return bits == 0;
        if (size == sizeof(ushort))
            return ReadAt<ushort>(ref bits, 0) == 0;
        if (size < sizeof(uint))
            return (ReadAt<ushort>(ref bits, 0) | ReadAt<ushort>(ref bits, size - sizeof(ushort))) == 0;
        if (size < sizeof(ulong))
            return (ReadAt<uint>(ref bits, 0) | ReadAt<uint>(ref bits, size - sizeof(uint))) == 0;
        if (size <= 2 * sizeof(ulong))
            return (ReadAt<ulong>(ref bits, 0) | ReadAt<ulong>(ref bits, size - sizeof(ulong))) == 0;

        // Nearly every filled slot shows in its first word.
        if (ReadAt<ulong>(ref bits, 0) != 0)
            return false;

        ulong rest = ReadAt<ulong>(ref bits, size - sizeof(ulong));
        for (int offset = sizeof(ulong); offset < size - sizeof(ulong); offset += sizeof(ulong))
            rest |= ReadAt<ulong>(ref bits, offset);
        return rest == 0;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static TWord ReadAt<TWord>(ref byte bits, int offset) where TWord : unmanaged =>
        Unsafe.ReadUnaligned<TWord>(ref Unsafe.Add(ref bits, offset));
}
