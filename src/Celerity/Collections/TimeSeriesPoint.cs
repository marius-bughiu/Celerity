namespace Celerity.Collections;

/// <summary>
/// One sample of a <see cref="CompressedTimeSeries"/>: a timestamp and the value observed at it.
/// </summary>
/// <remarks>
/// The timestamp is an opaque <see cref="long"/> — Unix seconds or milliseconds, <see cref="DateTime.Ticks"/>, a
/// sequence number — chosen by the caller. The series compresses best when consecutive timestamps are evenly
/// spaced, in whatever unit they are.
/// </remarks>
public readonly struct TimeSeriesPoint
{
    /// <summary>Initializes a new point.</summary>
    /// <param name="timestamp">The timestamp of the sample.</param>
    /// <param name="value">The value observed at <paramref name="timestamp"/>.</param>
    public TimeSeriesPoint(long timestamp, double value)
    {
        Timestamp = timestamp;
        Value = value;
    }

    /// <summary>Gets the timestamp of the sample.</summary>
    public long Timestamp { get; }

    /// <summary>
    /// Gets the value observed at <see cref="Timestamp"/>, bit for bit as it was appended — a <c>NaN</c> keeps its
    /// payload and <c>-0.0</c> stays negative.
    /// </summary>
    public double Value { get; }

    /// <summary>Deconstructs the point into its timestamp and value.</summary>
    /// <param name="timestamp">Receives <see cref="Timestamp"/>.</param>
    /// <param name="value">Receives <see cref="Value"/>.</param>
    public void Deconstruct(out long timestamp, out double value)
    {
        timestamp = Timestamp;
        value = Value;
    }

    /// <summary>Returns a string of the form <c>(timestamp, value)</c>.</summary>
    /// <returns>A human-readable representation of the point.</returns>
    public override string ToString() => $"({Timestamp}, {Value})";
}
