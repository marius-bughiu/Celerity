namespace Celerity.Collections;

/// <summary>
/// One result of a <see cref="HammingIndex{TValue}"/> query: a stored fingerprint, its Hamming distance to the
/// query and the value stored with it.
/// </summary>
/// <typeparam name="TValue">The type of the values stored in the index.</typeparam>
public readonly struct HammingMatch<TValue>
{
    /// <summary>Initializes a match.</summary>
    /// <param name="fingerprint">The stored fingerprint.</param>
    /// <param name="distance">The number of bits in which the fingerprint differs from the query.</param>
    /// <param name="value">The value stored with the fingerprint.</param>
    public HammingMatch(ulong fingerprint, int distance, TValue value)
    {
        Fingerprint = fingerprint;
        Distance = distance;
        Value = value;
    }

    /// <summary>The stored fingerprint.</summary>
    public ulong Fingerprint { get; }

    /// <summary>
    /// The Hamming distance from the query to <see cref="Fingerprint"/>: the number of bit positions in which
    /// the two differ, from 0 (identical) to 64.
    /// </summary>
    public int Distance { get; }

    /// <summary>The value stored with the fingerprint.</summary>
    public TValue Value { get; }
}
