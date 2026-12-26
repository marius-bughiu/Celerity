using System.Diagnostics;

namespace Celerity.Collections;

/// <summary>
/// Shared implementation of the <see cref="ISet{T}"/> set-algebra surface for the
/// mutable Celerity set family (<see cref="CeleritySet{T, THasher}"/>,
/// <see cref="SwissSet{T, THasher}"/>, <see cref="IntSet{THasher}"/>,
/// <see cref="LongSet{THasher}"/>). Every set in the family exposes the same
/// primitives — <c>Count</c>, <c>Contains</c>, <c>Add</c> (add-if-absent),
/// <c>Remove</c>, <c>Clear</c>, and enumeration — so the ten set-algebra operations
/// are written once here against those primitives rather than duplicated per type.
/// </summary>
/// <remarks>
/// <para>
/// The semantics match BCL <see cref="HashSet{T}"/>, including
/// duplicate-tolerant <c>other</c> sequences,
/// self-aliasing (<c>other</c> being the same instance as the set), and the
/// out-of-band <c>default(T)</c>/zero element each set handles specially — all of
/// which are covered by the concrete set's own <c>Contains</c>/<c>Add</c>/<c>Remove</c>.
/// The one exception is <c>ExceptWith</c> over a lazy view of the same set (for example
/// <c>s.ExceptWith(s.Where(...))</c>): the concrete <c>Remove</c> invalidates the enumerator the
/// view is reading, so it throws <see cref="InvalidOperationException"/> where
/// <see cref="HashSet{T}"/> completes. Materializing the view first avoids it.
/// </para>
/// <para>
/// <c>IsSupersetOf</c> and <c>Overlaps</c> stream <c>other</c> directly against the concrete set's
/// <c>Contains</c> and may stop early. <c>IsSubsetOf</c>, <c>IsProperSubsetOf</c>,
/// <c>IsProperSupersetOf</c> and <c>SetEquals</c> materialize <c>other</c> once into a distinct
/// <see cref="HashSet{T}"/> keyed by <see cref="EqualityComparer{T}.Default"/>, the equality this
/// mutable set family uses. <c>IsSubsetOf</c> skips that copy when the receiver is empty;
/// <c>IsProperSupersetOf</c> skips it when <c>other</c> is an empty <see cref="ICollection{T}"/>.
/// Streaming does not copy <c>other</c>, but obtaining its enumerator can still allocate.
/// </para>
/// <para>
/// Looking up an element of the set in that copy calls the element's <c>GetHashCode</c> and <c>Equals</c>, which may not
/// change the set. So <c>IntersectWith</c>, <c>IsSubsetOf</c>, <c>IsProperSubsetOf</c> and <c>SetEquals</c> compare the
/// set's version before and after the lookups. See <see cref="CallbackGuard"/>.
/// </para>
/// </remarks>
internal static class SetOperations
{
    // ── Mutating operations ───────────────────────────────────────────────────

    internal static void UnionWith<T>(ISet<T> self, IEnumerable<T> other)
    {
        ArgumentNullException.ThrowIfNull(other);
        if (ReferenceEquals(self, other))
            return; // union with itself is a no-op

        foreach (T item in other)
            self.Add(item);
    }

    internal static void ExceptWith<T>(ISet<T> self, IEnumerable<T> other)
    {
        ArgumentNullException.ThrowIfNull(other);
        if (self.Count == 0)
            return;
        if (ReferenceEquals(self, other))
        {
            self.Clear();
            return;
        }

        foreach (T item in other)
            self.Remove(item);
    }

    internal static void IntersectWith<T>(ISet<T> self, IEnumerable<T> other)
    {
        ArgumentNullException.ThrowIfNull(other);
        if (self.Count == 0 || ReferenceEquals(self, other))
            return;

        // An empty right-hand side intersects to nothing.
        if (other is ICollection<T> collection && collection.Count == 0)
        {
            self.Clear();
            return;
        }

        HashSet<T> o = MaterializeDistinct(other);

        // Find every element that is not also in `other` before removing any: a removal moves the
        // version on as well.
        int version = VersionOf(self);
        T[] elements = new T[self.Count];
        self.CopyTo(elements, 0);
        int dropped = 0;
        foreach (T item in elements)
        {
            if (!o.Contains(item))
                elements[dropped++] = item;
        }
        if (version != VersionOf(self))
            CallbackGuard.ThrowModified();

        foreach (T item in elements.AsSpan(0, dropped))
            self.Remove(item);
    }

    internal static void SymmetricExceptWith<T>(ISet<T> self, IEnumerable<T> other)
    {
        ArgumentNullException.ThrowIfNull(other);
        if (ReferenceEquals(self, other))
        {
            self.Clear(); // every element is in both, so the symmetric difference is empty
            return;
        }

        // Toggle each distinct element of `other`: present → remove, absent → add.
        // Materializing to a distinct set first ensures a duplicated element toggles
        // at most once (matching BCL semantics).
        HashSet<T> o = MaterializeDistinct(other);
        foreach (T item in o)
        {
            if (!self.Remove(item))
                self.Add(item);
        }
    }

    // ── Query operations ──────────────────────────────────────────────────────

    internal static bool IsSubsetOf<T>(ISet<T> self, IEnumerable<T> other)
    {
        ArgumentNullException.ThrowIfNull(other);
        if (self.Count == 0)
            return true; // the empty set is a subset of everything

        HashSet<T> o = MaterializeDistinct(other);
        if (self.Count > o.Count)
            return false;
        return AllElementsIn(self, o);
    }

    internal static bool IsProperSubsetOf<T>(ISet<T> self, IEnumerable<T> other)
    {
        ArgumentNullException.ThrowIfNull(other);
        HashSet<T> o = MaterializeDistinct(other);
        if (self.Count >= o.Count)
            return false;
        return AllElementsIn(self, o);
    }

    internal static bool IsSupersetOf<T>(ISet<T> self, IEnumerable<T> other)
    {
        ArgumentNullException.ThrowIfNull(other);
        foreach (T item in other)
        {
            if (!self.Contains(item))
                return false;
        }
        return true;
    }

    internal static bool IsProperSupersetOf<T>(ISet<T> self, IEnumerable<T> other)
    {
        ArgumentNullException.ThrowIfNull(other);

        // An empty right-hand side: a proper superset iff the set is non-empty.
        if (other is ICollection<T> collection && collection.Count == 0)
            return self.Count > 0;

        HashSet<T> o = MaterializeDistinct(other);
        if (self.Count <= o.Count)
            return false;
        foreach (T item in o)
        {
            if (!self.Contains(item))
                return false;
        }
        return true;
    }

    internal static bool Overlaps<T>(ISet<T> self, IEnumerable<T> other)
    {
        ArgumentNullException.ThrowIfNull(other);
        if (self.Count == 0)
            return false;

        foreach (T item in other)
        {
            if (self.Contains(item))
                return true;
        }
        return false;
    }

    internal static bool SetEquals<T>(ISet<T> self, IEnumerable<T> other)
    {
        ArgumentNullException.ThrowIfNull(other);
        HashSet<T> o = MaterializeDistinct(other);
        if (o.Count != self.Count)
            return false;
        return AllElementsIn(self, o);
    }

    // ── ICollection<T>.CopyTo ─────────────────────────────────────────────────

    // Copies the `count` elements of `source` into `array` starting at
    // `arrayIndex`, under the argument contract CopyToGuard owns for the whole library,
    // sets and dictionaries alike. Note that this is Dictionary<,>.CopyTo's contract rather
    // than HashSet<T>.CopyTo's: HashSet reports a past-the-end index as ArgumentException.
    internal static void CopyTo<T>(IEnumerable<T> source, int count, T[] array, int arrayIndex)
    {
        CopyToGuard.Validate(array, arrayIndex, count, CopyToGuard.SetElementsMessage);

        int i = arrayIndex;
        foreach (T item in source)
            array[i++] = item;
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    // Materializes `other` into a HashSet of its distinct elements keyed by the same
    // default equality the Celerity sets use. HashSet<T> tolerates a null / default
    // element, so the out-of-band default is captured here too.
    private static HashSet<T> MaterializeDistinct<T>(IEnumerable<T> other) =>
        new HashSet<T>(other, EqualityComparer<T>.Default);

    // Returns true iff every element of `self` is contained in `o`.
    private static bool AllElementsIn<T>(ISet<T> self, HashSet<T> o)
    {
        int version = VersionOf(self);
        foreach (T item in self)
        {
            // Where the loop goes on, the enumerator checks the version.
            if (!o.Contains(item))
            {
                if (version != VersionOf(self))
                    CallbackGuard.ThrowModified();
                return false;
            }
        }
        return true;
    }

    // The sets of numbers and enums are not `IVersioned`: comparing their elements runs none of the caller's code.
    private static int VersionOf<T>(ISet<T> self)
    {
        Debug.Assert(self is IVersioned || typeof(T).IsPrimitive || typeof(T).IsEnum,
            "A set whose elements can have an Equals of their own must be IVersioned.");
        return self is IVersioned versioned ? versioned.Version : 0;
    }
}
