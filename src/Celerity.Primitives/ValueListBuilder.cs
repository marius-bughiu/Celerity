using System;
using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

namespace Celerity.Primitives;

/// <summary>
/// A growable list for temporary values that starts in caller-provided scratch memory (typically a
/// <see langword="stackalloc"/> buffer) and spills into arrays rented from
/// <see cref="ArrayPool{T}.Shared"/>, so building, reading and discarding a short-lived list allocates
/// nothing on the managed heap.
/// </summary>
/// <typeparam name="T">The element type.</typeparam>
/// <remarks>
/// <para>
/// The commonest temporary collection in hot code is a list that is built, read once and thrown away:
/// the matches of a filter, the neighbours of a node, the tokens of a line. <c>new List&lt;T&gt;()</c>
/// pays for a heap object and a fresh array at every growth step, all of it garbage when the method
/// returns. The runtime has the fix and keeps it to itself: <c>System.Collections.Generic.ValueListBuilder&lt;T&gt;</c>
/// is <see langword="internal"/>, compiled separately into <c>System.Private.CoreLib</c> and
/// <c>System.Text.RegularExpressions</c>. This is a public type of the same shape.
/// </para>
/// <para>
/// <strong>Storage.</strong> Elements live in the scratch span given to the constructor until it is full.
/// The next add rents an array of twice the capacity (at least 4) from <see cref="ArrayPool{T}.Shared"/>,
/// copies the elements across and, if the old storage was itself a rental, returns it to the pool. The
/// pool may hand back a larger array than requested, so <see cref="Capacity"/> can exceed the request.
/// </para>
/// <para>
/// <strong>Disposal.</strong> <see cref="Dispose"/> returns the current rental, if any, and resets the
/// builder to empty with zero capacity; the builder may be used again afterwards and will rent on its next
/// add. When <typeparamref name="T"/> is a reference type or contains references, the whole array is
/// cleared before it goes back to the pool (including slots past <see cref="Count"/> that a span taken
/// earlier may have written), so the shared pool never keeps a caller's objects alive. A builder that is never disposed only forfeits the reuse: the rental is collected like
/// any other array.
/// </para>
/// <para>
/// <strong>Rules that keep it safe.</strong> This is a mutable <see langword="ref struct"/>, so:
/// </para>
/// <list type="bullet">
/// <item><description>Do not copy it. A copy shares the rented array, and disposing both returns the same
/// array to the pool twice, after which two later renters can be handed one array. Pass it by
/// <see langword="ref"/> to helper methods.</description></item>
/// <item><description>A span from <see cref="AsSpan"/>, a <see langword="ref"/> from the indexer and an
/// enumerator from <see cref="GetEnumerator"/> all point into the current storage. Any call that can grow
/// the builder (<see cref="Add"/>, <see cref="AddRange"/>, <see cref="AppendSpan"/>,
/// <see cref="Insert"/>, <see cref="EnsureCapacity"/>) or <see cref="Dispose"/> may move the elements and
/// return the old array to the pool, so do not keep using one across those calls. Unlike
/// <c>List&lt;T&gt;</c>, nothing detects the misuse.</description></item>
/// </list>
/// <para>
/// <strong>Keeping it fast.</strong> <see cref="Add"/>, the indexer, <see cref="AsSpan"/>,
/// <see cref="Count"/> and <see cref="Dispose"/> inline without taking the builder's address, so in a
/// method that uses only those the JIT keeps the count and the storage in registers and an
/// <see cref="Add"/> is one compare and one store. The other members are ordinary calls on the builder by
/// reference; using one in the same method makes the builder live in memory there, and each
/// <see cref="Add"/> then reloads its fields, much as <c>List&lt;T&gt;.Add</c> does.
/// </para>
/// <para>
/// To start on the stack, pass a <see langword="stackalloc"/> buffer for an unmanaged
/// <typeparamref name="T"/> (<c>new ValueListBuilder&lt;int&gt;(stackalloc int[64])</c>). For a reference
/// type, use the <see cref="ValueListBuilder{T}(int)"/> constructor, which rents straight away, or an
/// <c>[InlineArray]</c> struct local as the scratch.
/// </para>
/// </remarks>
public ref struct ValueListBuilder<T>
{
    // The capacity of the first rental when the builder starts with no storage at all.
    private const int MinimumGrowCapacity = 4;

    private Span<T> _span;
    private T[]? _rented;
    private int _count;

    /// <summary>
    /// Initializes an empty builder that stores its first elements in <paramref name="scratch"/>.
    /// </summary>
    /// <param name="scratch">
    /// Memory to use before the first rental, usually a <see langword="stackalloc"/> buffer. The builder
    /// writes into it and never returns it to the pool. Its existing contents are ignored. An empty span is
    /// allowed: the first add then rents.
    /// </param>
    public ValueListBuilder(Span<T> scratch)
    {
        _span = scratch;
        _rented = null;
        _count = 0;
    }

    /// <summary>
    /// Initializes an empty builder that rents room for at least <paramref name="initialCapacity"/>
    /// elements from <see cref="ArrayPool{T}.Shared"/> straight away.
    /// </summary>
    /// <param name="initialCapacity">
    /// The number of elements to make room for. <c>0</c> rents nothing; the first add then rents.
    /// </param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="initialCapacity"/> is negative.</exception>
    public ValueListBuilder(int initialCapacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(initialCapacity);

        _count = 0;
        if (initialCapacity == 0)
        {
            _rented = null;
            _span = default;
        }
        else
        {
            _rented = ArrayPool<T>.Shared.Rent(initialCapacity);
            _span = _rented;
        }
    }

    /// <summary>
    /// Gets the number of elements in the builder.
    /// </summary>
    public readonly int Count => _count;

    /// <summary>
    /// Gets the number of elements the current storage can hold before the next add has to grow it.
    /// </summary>
    public readonly int Capacity => _span.Length;

    /// <summary>
    /// Gets a reference to the element at <paramref name="index"/>.
    /// </summary>
    /// <param name="index">A position in <c>[0, Count)</c>.</param>
    /// <returns>A reference into the current storage; see the remarks on <see cref="ValueListBuilder{T}"/>
    /// for how long it stays valid.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is negative or not less than
    /// <see cref="Count"/>.</exception>
    public readonly ref T this[int index]
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get
        {
            if ((uint)index >= (uint)_count)
                ThrowIndexOutOfRange(index);

            return ref _span[index];
        }
    }

    /// <summary>
    /// Adds <paramref name="item"/> to the end of the builder, growing the storage if it is full.
    /// </summary>
    /// <param name="item">The element to add.</param>
    /// <exception cref="OutOfMemoryException">The builder already holds <see cref="Array.MaxLength"/> elements.</exception>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Add(T item)
    {
        int count = _count;
        Span<T> span = _span;
        if ((uint)count < (uint)span.Length)
        {
            span[count] = item;
            _count = count + 1;
        }
        else
        {
            // The slow path is a static call that takes the storage by value, so the builder's address never
            // escapes and the JIT can keep _count and the span in registers across an Add loop.
            T[] next = Grow(span, _rented, count, 1);
            next[count] = item;
            _rented = next;
            _span = next;
            _count = count + 1;
        }
    }

    /// <summary>
    /// Adds every element of <paramref name="items"/> to the end of the builder, in order.
    /// </summary>
    /// <param name="items">The elements to add. May be empty.</param>
    /// <exception cref="OutOfMemoryException">The result would exceed <see cref="Array.MaxLength"/> elements;
    /// the builder is unchanged.</exception>
    /// <remarks>
    /// <paramref name="items"/> may overlap the builder's own storage (for example
    /// <c>builder.AddRange(builder.AsSpan())</c>): when the add has to grow, the old array goes back to the
    /// pool only after the copy.
    /// </remarks>
    public void AddRange(scoped ReadOnlySpan<T> items)
    {
        int count = _count;
        if (items.Length > _span.Length - count)
        {
            T[]? previous = _rented;
            T[] next = RentLarger(_span.Slice(0, count), _span.Length, items.Length);
            items.CopyTo(next.AsSpan(count));
            _rented = next;
            _span = next;
            _count = count + items.Length;
            if (previous != null)
                ReturnToPool(previous);

            return;
        }

        items.CopyTo(_span.Slice(count));
        _count = count + items.Length;
    }

    /// <summary>
    /// Extends the builder by <paramref name="count"/> elements and returns the span covering them, so a
    /// caller can write a block of results in place (a decoder, a <c>CopyTo</c>, a vectorized loop) without
    /// adding them one at a time.
    /// </summary>
    /// <param name="count">The number of elements to append. May be <c>0</c>.</param>
    /// <returns>
    /// The <paramref name="count"/> new slots at the end of the builder. They are already counted in
    /// <see cref="Count"/>. Their contents are unspecified (a pooled array is not cleared on rent), so write
    /// every slot before reading it.
    /// </returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="count"/> is negative.</exception>
    /// <exception cref="OutOfMemoryException">The result would exceed <see cref="Array.MaxLength"/> elements;
    /// the builder is unchanged.</exception>
    public Span<T> AppendSpan(int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);

        if (count > _span.Length - _count)
            Grow(count);

        int start = _count;
        _count = start + count;
        return _span.Slice(start, count);
    }

    /// <summary>
    /// Inserts <paramref name="item"/> at <paramref name="index"/>, shifting the elements at and after it
    /// one place toward the end.
    /// </summary>
    /// <param name="index">A position in <c>[0, Count]</c>; <see cref="Count"/> appends.</param>
    /// <param name="item">The element to insert.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is negative or greater than
    /// <see cref="Count"/>.</exception>
    /// <exception cref="OutOfMemoryException">The builder already holds <see cref="Array.MaxLength"/> elements.</exception>
    public void Insert(int index, T item)
    {
        if ((uint)index > (uint)_count)
            ThrowIndexOutOfRange(index);

        if (_count == _span.Length)
            Grow(1);

        int count = _count;
        _span.Slice(index, count - index).CopyTo(_span.Slice(index + 1));
        _span[index] = item;
        _count = count + 1;
    }

    /// <summary>
    /// Removes the element at <paramref name="index"/>, shifting the elements after it one place toward the
    /// start.
    /// </summary>
    /// <param name="index">A position in <c>[0, Count)</c>.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is negative or not less than
    /// <see cref="Count"/>.</exception>
    public void RemoveAt(int index)
    {
        if ((uint)index >= (uint)_count)
            ThrowIndexOutOfRange(index);

        int last = _count - 1;
        _span.Slice(index + 1, last - index).CopyTo(_span.Slice(index));
        if (RuntimeHelpers.IsReferenceOrContainsReferences<T>())
            _span[last] = default!;

        _count = last;
    }

    /// <summary>
    /// Removes and returns the last element, if there is one — the builder used as a stack.
    /// </summary>
    /// <param name="item">The removed element, or <see langword="default"/> when the builder is empty.</param>
    /// <returns><see langword="true"/> if an element was removed; <see langword="false"/> if the builder was empty.</returns>
    public bool TryPop([MaybeNullWhen(false)] out T item)
    {
        int count = _count;
        if (count == 0)
        {
            item = default;
            return false;
        }

        // Read into a local and assign the out parameter last: it may alias the very slot being cleared
        // (TryPop(out scratch[^1]) over caller scratch).
        count--;
        T popped = _span[count];
        if (RuntimeHelpers.IsReferenceOrContainsReferences<T>())
            _span[count] = default!;

        _count = count;
        item = popped;
        return true;
    }

    /// <summary>
    /// Removes every element. The storage is kept, so the builder can be refilled without renting again.
    /// </summary>
    /// <remarks>
    /// When <typeparamref name="T"/> is a reference type or contains references, the slots that held
    /// elements are cleared so the builder does not keep the removed objects alive.
    /// </remarks>
    public void Clear()
    {
        if (RuntimeHelpers.IsReferenceOrContainsReferences<T>())
            _span.Slice(0, _count).Clear();

        _count = 0;
    }

    /// <summary>
    /// Ensures the storage can hold at least <paramref name="capacity"/> elements without growing again.
    /// </summary>
    /// <param name="capacity">The minimum capacity required.</param>
    /// <returns>The capacity after the call, which may exceed <paramref name="capacity"/>.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="capacity"/> is negative.</exception>
    /// <exception cref="OutOfMemoryException"><paramref name="capacity"/> exceeds <see cref="Array.MaxLength"/>.</exception>
    public int EnsureCapacity(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(capacity);

        if (capacity > _span.Length)
            Grow(capacity - _count);

        return _span.Length;
    }

    /// <summary>
    /// Returns the elements as a span over the current storage, without copying. Writes through the span
    /// change the builder's elements, so it can be sorted or filled in place.
    /// </summary>
    /// <returns>The first <see cref="Count"/> slots of the storage; see the remarks on
    /// <see cref="ValueListBuilder{T}"/> for how long the span stays valid.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly Span<T> AsSpan() => _span.Slice(0, _count);

    /// <summary>
    /// Copies the elements into a new array of exactly <see cref="Count"/> elements.
    /// </summary>
    /// <returns>A new array, or <see cref="Array.Empty{T}"/> when the builder is empty. The builder is
    /// unchanged and still owns its storage; dispose it as usual.</returns>
    public readonly T[] ToArray()
    {
        if (_count == 0)
            return Array.Empty<T>();

        var result = new T[_count];
        _span.Slice(0, _count).CopyTo(result);
        return result;
    }

    /// <summary>
    /// Returns an enumerator over the elements, so the builder works in a <see langword="foreach"/>
    /// (including <c>foreach (ref var x in builder)</c>).
    /// </summary>
    /// <returns>An enumerator over <see cref="AsSpan"/>. It does not detect a modification of the builder;
    /// see the remarks on <see cref="ValueListBuilder{T}"/>.</returns>
    public readonly Span<T>.Enumerator GetEnumerator() => AsSpan().GetEnumerator();

    /// <summary>
    /// Returns the rented array, if any, to <see cref="ArrayPool{T}.Shared"/> and resets the builder to empty
    /// with zero capacity. Calling it more than once is harmless; the builder can be used again afterwards.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Dispose()
    {
        T[]? toReturn = _rented;
        this = default;

        if (toReturn != null)
            ReturnToPool(toReturn);
    }

    private void Grow(int additional)
    {
        T[] next = Grow(_span, _rented, _count, additional);
        _rented = next;
        _span = next;
    }

    // Rents a larger array, copies the first `count` elements of `storage` into it, returns the old rental
    // (if any) to the pool, and hands back the new array for the caller to store. Static, with the storage
    // passed by value, so calling it does not take the builder's address. The rent happens before anything
    // is returned or stored, so an OutOfMemoryException leaves the builder exactly as it was.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static T[] Grow(Span<T> storage, T[]? rented, int count, int additional)
    {
        T[] next = RentLarger(storage.Slice(0, count), storage.Length, additional);
        if (rented != null)
            ReturnToPool(rented);

        return next;
    }

    // Rents an array with room for `elements` plus `additional` more (at least double `capacity`, and at
    // least MinimumGrowCapacity) and copies `elements` to its start.
    private static T[] RentLarger(ReadOnlySpan<T> elements, int capacity, int additional)
    {
        long required = (long)elements.Length + additional;
        if (required > Array.MaxLength)
            ThrowTooLarge();

        long doubled = Math.Max((long)capacity * 2, MinimumGrowCapacity);
        int newCapacity = (int)Math.Min(Math.Max(doubled, required), Array.MaxLength);

        T[] next = ArrayPool<T>.Shared.Rent(newCapacity);
        elements.CopyTo(next);
        return next;
    }

    // Clears the whole array, not just the counted prefix, when T holds references: a span taken before a
    // Clear / RemoveAt / TryPop can still write past the current count, and an object stored that way must
    // not stay rooted in the shared pool.
    private static void ReturnToPool(T[] array)
        => ArrayPool<T>.Shared.Return(array, clearArray: RuntimeHelpers.IsReferenceOrContainsReferences<T>());

    [DoesNotReturn]
    private static void ThrowIndexOutOfRange(int index)
        => throw new ArgumentOutOfRangeException(nameof(index), index, "Index must be within the bounds of the builder.");

    [DoesNotReturn]
    private static void ThrowTooLarge()
        => throw new OutOfMemoryException("The builder cannot hold more than Array.MaxLength elements.");
}
