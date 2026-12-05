using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Celerity.Collections;

/// <summary>
/// The <strong>cosine distance</strong>, <c>1 − (x · y) / (‖x‖ ‖y‖)</c>: compares direction and ignores length,
/// in <c>[0, 2]</c>.
/// </summary>
/// <remarks>
/// <para>
/// Use it for vectors whose length carries no meaning (term-frequency vectors, embeddings that are not
/// normalised). For embeddings that are already unit length, <see cref="DotProductDistance"/> gives the same
/// answer without computing the two norms on every call.
/// </para>
/// <para>
/// A zero vector has no direction: its distance to anything, itself included, is defined as <c>1</c>, the
/// distance of two orthogonal vectors, rather than the <c>NaN</c> that dividing by a zero norm would give.
/// Rounding can put the result of two nearly parallel vectors a hair outside <c>[0, 2]</c>.
/// </para>
/// </remarks>
public readonly struct CosineDistance : IVectorDistance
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
        var dotV = Vector<float>.Zero;
        var xxV = Vector<float>.Zero;
        var yyV = Vector<float>.Zero;
        for (; i <= length - Vector<float>.Count; i += Vector<float>.Count)
        {
            var vx = Vector.LoadUnsafe(ref xr, (nuint)i);
            var vy = Vector.LoadUnsafe(ref yr, (nuint)i);
            dotV += vx * vy;
            xxV += vx * vx;
            yyV += vy * vy;
        }

        float dot = Vector.Sum(dotV);
        float xx = Vector.Sum(xxV);
        float yy = Vector.Sum(yyV);
        for (; i < length; i++)
        {
            float a = Unsafe.Add(ref xr, i);
            float b = Unsafe.Add(ref yr, i);
            dot += a * b;
            xx += a * a;
            yy += b * b;
        }

        // A squared norm below the smallest normal float has underflowed, wholly or in part: a tiny but nonzero
        // vector would read as the zero vector, or as a direction rounded off. Redo the sums in double, whose range
        // squares any float component without loss of exponent.
        if (xx < MinNormal || yy < MinNormal)
            return ComputeInDouble(x, y);

        // Each norm is rooted before the product so that two large vectors cannot overflow the denominator.
        return 1f - (dot / (MathF.Sqrt(xx) * MathF.Sqrt(yy)));
    }

    // The smallest positive normal float, 2^-126.
    private const float MinNormal = 1.17549435E-38f;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static float ComputeInDouble(ReadOnlySpan<float> x, ReadOnlySpan<float> y)
    {
        double dot = 0;
        double xx = 0;
        double yy = 0;
        for (int i = 0; i < x.Length; i++)
        {
            double a = x[i];
            double b = y[i];
            dot += a * b;
            xx += a * a;
            yy += b * b;
        }

        double denominator = Math.Sqrt(xx) * Math.Sqrt(yy);
        return denominator == 0 ? 1f : (float)(1 - (dot / denominator));
    }
}
