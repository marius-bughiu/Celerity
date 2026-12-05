using Celerity.Collections;

namespace Celerity.Tests.Collections;

/// <summary>
/// The three shipped <see cref="IVectorDistance"/> metrics against scalar double-precision references, at
/// lengths that run only the scalar tail, only the vector loop, and both.
/// </summary>
public class VectorDistanceTests
{
    public static TheoryData<int> Lengths => new() { 0, 1, 3, 4, 8, 16, 17, 31, 64, 100 };

    [Theory]
    [MemberData(nameof(Lengths))]
    public void SquaredEuclidean_ShouldMatchTheScalarSum(int length)
    {
        var (x, y) = Pair(length, seed: length);
        double expected = x.Zip(y, (a, b) => (double)(a - b) * (a - b)).Sum();

        Assert.Equal(expected, default(SquaredEuclideanDistance).Compute(x, y), 3);
    }

    [Theory]
    [MemberData(nameof(Lengths))]
    public void DotProduct_ShouldBeOneMinusTheScalarDot(int length)
    {
        var (x, y) = Pair(length, seed: length + 100);
        double expected = 1 - x.Zip(y, (a, b) => (double)a * b).Sum();

        Assert.Equal(expected, default(DotProductDistance).Compute(x, y), 3);
    }

    [Theory]
    [MemberData(nameof(Lengths))]
    public void Cosine_ShouldBeOneMinusTheScalarCosine(int length)
    {
        var (x, y) = Pair(length, seed: length + 200);
        double dot = x.Zip(y, (a, b) => (double)a * b).Sum();
        double norms = Math.Sqrt(x.Sum(a => (double)a * a)) * Math.Sqrt(y.Sum(b => (double)b * b));
        double expected = norms == 0 ? 1 : 1 - (dot / norms);

        Assert.Equal(expected, default(CosineDistance).Compute(x, y), 4);
    }

    [Fact]
    public void Cosine_ShouldIgnoreLength_AndSpanZeroToTwo()
    {
        var cosine = default(CosineDistance);
        float[] x = { 1, 2, 3, 4, 5, 6, 7, 8, 9 };
        float[] doubled = x.Select(v => v * 2).ToArray();
        float[] negated = x.Select(v => -v).ToArray();

        Assert.Equal(0f, cosine.Compute(x, doubled), 5);
        Assert.Equal(2f, cosine.Compute(x, negated), 5);
        Assert.Equal(1f, cosine.Compute(new float[] { 1, 0 }, new float[] { 0, 1 }), 6);
    }

    [Fact]
    public void Cosine_OfAZeroVector_ShouldBeOne()
    {
        var cosine = default(CosineDistance);
        float[] zero = new float[20];

        Assert.Equal(1f, cosine.Compute(zero, Enumerable.Range(1, 20).Select(i => (float)i).ToArray()));
        Assert.Equal(1f, cosine.Compute(zero, zero));
    }

    [Theory]
    [InlineData(1e-23f)]
    [InlineData(1e-30f)]
    [InlineData(1e-44f)]
    public void Cosine_OfTinyNonzeroVectors_ShouldNotReadAsZeroVectors(float scale)
    {
        // Squaring these underflows in float; the metric must still see their directions.
        var cosine = default(CosineDistance);
        float[] x = { scale, 0, 0 };
        float[] negated = { -scale, 0, 0 };
        float[] orthogonal = { 0, scale, 0 };
        float[] large = { 1, 0, 0 };

        Assert.Equal(0f, cosine.Compute(x, x), 5);
        Assert.Equal(2f, cosine.Compute(x, negated), 5);
        Assert.Equal(1f, cosine.Compute(x, orthogonal), 5);
        Assert.Equal(0f, cosine.Compute(x, large), 5);
        Assert.Equal(0f, cosine.Compute(large, x), 5);
    }

    [Fact]
    public void Cosine_ShouldKeepUnderflowedProducts_WhenTheNormsAreNormal()
    {
        // Each norm is just above the smallest normal float thanks to the first component, but every other
        // product (~6.8e-46) underflows to zero in float, and together they carry the difference in direction.
        const int Length = 1 << 20;
        var x = new float[Length];
        var y = new float[Length];
        x[0] = y[0] = 1.1e-19f;
        for (int i = 1; i < Length; i++)
        {
            x[i] = 2.6e-23f;
            y[i] = -2.6e-23f;
        }

        double head = 1.1e-19f * (double)1.1e-19f;
        double tail = (Length - 1) * (2.6e-23f * (double)2.6e-23f);
        double expected = 1 - ((head - tail) / (head + tail)); // ≈ 0.11068

        Assert.Equal(expected, default(CosineDistance).Compute(x, y), 4);
    }

    [Theory]
    [InlineData(1e20f)]
    [InlineData(3e38f)]
    public void Cosine_OfHugeVectors_ShouldStayFinite(float scale)
    {
        // Squared norms overflow float to infinity here; direction alone decides the answer.
        var cosine = default(CosineDistance);
        float[] x = { scale, scale, 0 };
        float[] same = { scale / 2, scale / 2, 0 };
        float[] opposite = { -scale, -scale, 0 };
        float[] orthogonal = { 0, 0, scale };
        float[] unit = { 1, 0, 0 };

        Assert.Equal(0f, cosine.Compute(x, same), 5);
        Assert.Equal(2f, cosine.Compute(x, opposite), 5);
        Assert.Equal(1f, cosine.Compute(x, orthogonal), 5);
        Assert.Equal(1 - Math.Sqrt(0.5), cosine.Compute(unit, x), 5);
    }

    [Fact]
    public void Cosine_ShouldStayFinite_WhenOnlyTheDotProductOverflows()
    {
        // Both squared norms round to just below float.MaxValue, but the dot product overflows to infinity.
        float[] x = { 1.28691107e19f, 1.03722286e19f, 8.19055678e18f };
        float[] y = { 1.28695263e19f, 1.03719802e19f, 8.19021759e18f };
        double dot = 0, xx = 0, yy = 0;
        for (int i = 0; i < 3; i++)
        {
            dot += (double)x[i] * y[i];
            xx += (double)x[i] * x[i];
            yy += (double)y[i] * y[i];
        }

        float actual = default(CosineDistance).Compute(x, y);

        Assert.True(float.IsFinite(actual));
        Assert.Equal(1 - (dot / Math.Sqrt(xx * yy)), actual, 5);
    }

    [Fact]
    public void Cosine_OfATinyVectorAgainstTheZeroVector_ShouldBeOne()
    {
        Assert.Equal(1f, default(CosineDistance).Compute(new[] { 1e-30f, 0f }, new float[2]));
    }

    [Fact]
    public void SquaredEuclidean_ShouldBeZeroForEqualVectors_AndSymmetric()
    {
        var (x, y) = Pair(23, seed: 9);
        var metric = default(SquaredEuclideanDistance);

        Assert.Equal(0f, metric.Compute(x, x));
        Assert.Equal(metric.Compute(x, y), metric.Compute(y, x));
    }

    [Fact]
    public void EveryMetric_ShouldRejectVectorsOfDifferentLengths()
    {
        float[] three = new float[3];
        float[] four = new float[4];

        Assert.Throws<ArgumentException>(() => default(SquaredEuclideanDistance).Compute(three, four));
        Assert.Throws<ArgumentException>(() => default(DotProductDistance).Compute(four, three));
        Assert.Throws<ArgumentException>(() => default(CosineDistance).Compute(three, four));
    }

    [Fact]
    public void EveryMetric_ShouldStayFinite_AtTheIndexMagnitudeLimit()
    {
        // The index admits components up to 1e15 and dimensions up to 2^20; check the largest sums stay finite
        // at a dimension that still exercises the vector loop.
        float[] x = Enumerable.Repeat(1e15f, 4096).ToArray();
        float[] y = Enumerable.Repeat(-1e15f, 4096).ToArray();

        Assert.True(float.IsFinite(default(SquaredEuclideanDistance).Compute(x, y)));
        Assert.True(float.IsFinite(default(DotProductDistance).Compute(x, y)));
        Assert.Equal(2f, default(CosineDistance).Compute(x, y), 4);
    }

    private static (float[] X, float[] Y) Pair(int length, int seed)
    {
        var rand = new Random(seed);
        float[] x = Enumerable.Range(0, length).Select(_ => (float)((rand.NextDouble() * 2) - 1)).ToArray();
        float[] y = Enumerable.Range(0, length).Select(_ => (float)((rand.NextDouble() * 2) - 1)).ToArray();
        return (x, y);
    }
}
