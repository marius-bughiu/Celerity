using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Celerity.Collections;

/// <summary>
/// The <strong>squared Euclidean distance</strong>, <c>Σ (xᵢ − yᵢ)²</c>: the default metric for
/// <see cref="HnswIndex{TValue, TDistance}"/> over raw feature vectors and coordinates.
/// </summary>
/// <remarks>
/// The square root is skipped because it does not change which vector is nearest, so the result orders
/// neighbours exactly as the Euclidean distance does at lower cost. Take <see cref="Math.Sqrt"/> of a reported
/// distance if the true length is needed. The sum is computed with <see cref="Vector{T}"/>, so its rounding
/// can differ in the last bits from a left-to-right scalar loop. The sum is a <see cref="float"/>, so vectors far
/// enough apart (components differing by more than about 1e19) overflow it to infinity, and such distances
/// compare equal; <see cref="HnswIndex{TValue, TDistance}"/> bounds its components so that cannot happen there.
/// </remarks>
public readonly struct SquaredEuclideanDistance : IVectorDistance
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
        var sum = Vector<float>.Zero;
        for (; i <= length - Vector<float>.Count; i += Vector<float>.Count)
        {
            var diff = Vector.LoadUnsafe(ref xr, (nuint)i) - Vector.LoadUnsafe(ref yr, (nuint)i);
            sum += diff * diff;
        }

        float result = Vector.Sum(sum);
        for (; i < length; i++)
        {
            float diff = Unsafe.Add(ref xr, i) - Unsafe.Add(ref yr, i);
            result += diff * diff;
        }

        return result;
    }
}
