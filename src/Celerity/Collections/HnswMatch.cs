namespace Celerity.Collections;

/// <summary>
/// One result of a <see cref="HnswIndex{TValue, TDistance}"/> search: a stored vector's id, its distance to the
/// query and the value stored with it.
/// </summary>
/// <typeparam name="TValue">The type of the values stored in the index.</typeparam>
public readonly struct HnswMatch<TValue>
{
    /// <summary>Initializes a match.</summary>
    /// <param name="id">The dense id <see cref="HnswIndex{TValue, TDistance}.Add"/> returned for the vector.</param>
    /// <param name="distance">The distance from the query to the vector.</param>
    /// <param name="value">The value stored with the vector.</param>
    public HnswMatch(int id, float distance, TValue value)
    {
        Id = id;
        Distance = distance;
        Value = value;
    }

    /// <summary>
    /// The dense id <see cref="HnswIndex{TValue, TDistance}.Add"/> returned for the vector: pass it to
    /// <see cref="HnswIndex{TValue, TDistance}.GetVector"/> to read the vector back.
    /// </summary>
    public int Id { get; }

    /// <summary>The distance from the query to the vector, under the index's metric; smaller is nearer.</summary>
    public float Distance { get; }

    /// <summary>The value stored with the vector.</summary>
    public TValue Value { get; }
}
