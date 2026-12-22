namespace Celerity.Collections;

/// <summary>
/// A distance between two equal-length <see cref="float"/> vectors, used by
/// <see cref="HnswIndex{TValue, TDistance}"/> to decide which stored vectors are nearest to a query.
/// </summary>
/// <remarks>
/// <para>
/// Implement this on a <see langword="struct"/> and pass it as a generic argument constrained to
/// <c>struct, IVectorDistance</c>, the same way the hashers are passed: the JIT then specializes the index for
/// the metric and inlines <see cref="Compute"/> into the search loop instead of making an interface call per
/// distance. The index calls the metric through <c>default(TDistance)</c>, so an implementation must not rely
/// on instance state.
/// </para>
/// <para>
/// A smaller result means nearer. The index never needs a true metric — the triangle inequality is not
/// required — but it does need the value to be finite and to order neighbours consistently: the same pair of
/// vectors must always give the same result, and <c>Compute(x, y)</c> should equal <c>Compute(y, x)</c>.
/// </para>
/// <para>
/// <see cref="Compute"/> must not call back into the index it is measuring for. During an
/// <see cref="HnswIndex{TValue, TDistance}.Add"/>, that index's <c>Add</c>, <c>Search</c> and <c>Clear</c> throw
/// <see cref="InvalidOperationException"/>.
/// </para>
/// <para>
/// Three implementations ship: <see cref="SquaredEuclideanDistance"/>, <see cref="CosineDistance"/> and
/// <see cref="DotProductDistance"/>.
/// </para>
/// </remarks>
public interface IVectorDistance
{
    /// <summary>Computes the distance between <paramref name="x"/> and <paramref name="y"/>.</summary>
    /// <param name="x">The first vector.</param>
    /// <param name="y">The second vector. Must have the same length as <paramref name="x"/>.</param>
    /// <returns>The distance; smaller means nearer.</returns>
    /// <exception cref="ArgumentException">The two vectors have different lengths.</exception>
    float Compute(ReadOnlySpan<float> x, ReadOnlySpan<float> y);
}
