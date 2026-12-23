using System.Diagnostics;
using System.Runtime.CompilerServices;
using Celerity.Hashing;

namespace Celerity.Collections;

/// <summary>
/// Resolves, once per closed generic instantiation, whether <typeparamref name="THasher"/>
/// carries genuine 64-bit entropy — i.e. whether it also implements
/// <see cref="IHashProvider64{T}"/> — and gives the probabilistic sketches a single place
/// to call it.
/// </summary>
/// <remarks>
/// <para>
/// The sketches never store the elements they see, so two elements whose hashes collide are
/// indistinguishable forever and the collision shows up directly in the error budget. A
/// 32-bit <see cref="IHashProvider{T}"/> code widened by a bijective finalizer occupies the
/// full 64-bit range but reaches only 2^32 distinct values, which puts a floor under that
/// budget no amount of extra memory can lift. When the hasher implements
/// <see cref="IHashProvider64{T}"/> the sketch takes its 64-bit result directly and the
/// floor disappears.
/// </para>
/// <para>
/// The sketches ask <see cref="IsNative64"/> for every element, so asking must not allocate. Over
/// most value types, such as <see cref="int"/>, it is a type test that the JIT folds to a constant,
/// and exactly one of the two arms is compiled into the caller. Reference types share one compiled
/// body, though, and so do the instantiations of a generic struct over them, such as
/// <c>(string, int)</c>. There the type test does not fold and can box the hasher each time it
/// runs, so the answer is whether <c>Native</c> is set instead: the static initializer of the
/// closed generic type boxes the hasher <strong>once</strong>, and every 64-bit hash goes through
/// that one box.
/// </para>
/// <para>
/// Two kinds of shared code are not noticed and can still box on every call: an element type that
/// is generic over a reference type but holds no reference, such as an <c>Id&lt;Customer&gt;</c>
/// around an <see cref="int"/>, and a 32-bit hasher that is generic over a reference type, used
/// with an element type like <see cref="int"/>. Noticing them would slow down <see cref="int"/>
/// itself: Mono does not fold <c>typeof(T).IsGenericType</c>, and reading <c>Native</c> for every
/// <typeparamref name="T"/> costs a static access per element under Native AOT.
/// </para>
/// <para>
/// <strong>Precondition:</strong> the shared instance is <c>default(THasher)</c>, so a caller
/// may only use this type when it hashes through <c>default(THasher)</c> itself. Every sketch
/// does: each either assigns <c>_hasher = default</c> in its constructor and keeps the field
/// <c>readonly</c>, or (the HyperLogLog pair, through <c>HyperLogLogHash</c>) calls
/// <c>default(THasher)</c> directly, and none of them exposes a constructor that accepts a hasher
/// instance — so the shared instance is indistinguishable from the one they hash through, even
/// for a hasher struct that carries state. Should a sketch ever gain a hasher-instance constructor, that
/// equivalence breaks and the 64-bit path would silently hash with the default instead; the
/// invariant is pinned by <c>SketchHashProvider64Tests.Sketches_DoNotExposeAHasherInstanceConstructor</c>
/// so it cannot rot unnoticed.
/// </para>
/// </remarks>
/// <typeparam name="T">The element type being hashed.</typeparam>
/// <typeparam name="THasher">The sketch's hasher type.</typeparam>
internal static class Hash64Source<T, THasher> where THasher : struct, IHashProvider<T>
{
    // The boxed default(THasher), or null when it has no 64-bit result.
    private static readonly IHashProvider64<T>? Native = default(THasher) as IHashProvider64<T>;

    /// <summary>
    /// <c>true</c> when <typeparamref name="THasher"/> also implements
    /// <see cref="IHashProvider64{T}"/>. A JIT-time constant over element types like
    /// <see cref="int"/>, a field read over <see cref="string"/>.
    /// </summary>
    internal static bool IsNative64
    {
        // The condition picks out reference types and generic structs that hold a reference. CoreCLR and
        // Native AOT fold all of it, so one arm is compiled. Mono calls IsGenericType, which is why it
        // comes last: only a struct that holds a reference gets that far.
        //
        // The type test is written with `is` rather than Type.IsAssignableFrom so that no interface is
        // looked up through reflection on a trimmed or AOT-published path.
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => !typeof(T).IsValueType
            || (RuntimeHelpers.IsReferenceOrContainsReferences<T>() && typeof(T).IsGenericType)
            ? Native is not null
            : default(THasher) is IHashProvider64<T>;
    }

    /// <summary>
    /// Returns the hasher's native 64-bit code. Only valid when <see cref="IsNative64"/> is
    /// <c>true</c>; callers guard on it.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static ulong Hash64(T item)
    {
        // Names the precondition so a caller that forgets the IsNative64 guard fails in a
        // debug build with the reason, rather than as a bare NullReferenceException from a
        // helper five call sites away. Compiled out of release builds entirely.
        Debug.Assert(Native is not null,
            $"{nameof(Hash64)} requires {nameof(IsNative64)}; {typeof(THasher)} does not implement IHashProvider64<{typeof(T)}>.");

        return Native!.Hash64(item);
    }
}
