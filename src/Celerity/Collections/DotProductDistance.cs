using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Celerity.Collections;

/// <summary>
/// <c>1 − x · y</c>: the <strong>cosine distance of unit-length vectors</strong>, computed without the two
/// norms that <see cref="CosineDistance"/> pays for on every call.
/// </summary>
/// <remarks>
/// <para>
/// Most embedding models emit vectors that are already normalised to length 1, and for those
/// <c>1 − x · y</c> equals <see cref="CosineDistance"/>'s <c>1 − cos θ</c> at roughly a third of the
/// arithmetic. Normalise vectors before adding or querying them if the source does not.
/// </para>
/// <para>
/// On vectors that are <em>not</em> unit length the result is still a valid ordering for maximum
/// inner-product search — a larger dot product reads as nearer — but it can be negative, and HNSW's
/// neighbour selection assumes something closer to a metric, so recall on such data is lower than with a
/// true distance. Prefer <see cref="CosineDistance"/> or <see cref="SquaredEuclideanDistance"/> there.
/// </para>
/// <para>
/// The dot product is summed in <see cref="float"/>, so components large enough for it to overflow (beyond about
/// 1e19 in magnitude) give an infinite or <c>NaN</c> result; <see cref="HnswIndex{TValue, TDistance}"/> bounds
/// its components so that cannot happen there, and unit-length vectors are nowhere near it.
/// </para>
/// </remarks>
public readonly struct DotProductDistance : IVectorDistance
{
    /// <inheritdoc />
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public float Compute(ReadOnlySpan<float> x, ReadOnlySpan<float> y)
    {
        if (x.Length != y.Length)
            VectorDistanceGuard.ThrowLengthMismatch();

        ref float xr = ref MemoryMarshal.GetReference(x);
        ref float yr = ref MemoryMarshal.GetReference(y);
        int length = x.Length;
        int i = 0;
        var dot = Vector<float>.Zero;
        for (; i <= length - Vector<float>.Count; i += Vector<float>.Count)
            dot += Vector.LoadUnsafe(ref xr, (nuint)i) * Vector.LoadUnsafe(ref yr, (nuint)i);

        float result = Vector.Sum(dot);
        for (; i < length; i++)
            result += Unsafe.Add(ref xr, i) * Unsafe.Add(ref yr, i);

        return 1f - result;
    }
}
