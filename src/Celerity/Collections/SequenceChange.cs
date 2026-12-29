namespace Celerity.Collections;

/// <summary>
/// One difference reported by <see cref="SequenceDiff"/>: a run of the first sequence and the run of the second
/// that takes its place.
/// </summary>
/// <remarks>
/// A change with a <see cref="FirstLength"/> of 0 is a pure insertion and one with a <see cref="SecondLength"/> of
/// 0 a pure deletion. The two are never both 0.
/// </remarks>
/// <param name="FirstStart">
/// The index in the first sequence where the removed run starts. For an insertion, the index the inserted elements
/// go in front of, which is the sequence's length when they go at the end.
/// </param>
/// <param name="FirstLength">The number of elements removed from the first sequence.</param>
/// <param name="SecondStart">
/// The index in the second sequence where the added run starts. For a deletion, the index the removed elements
/// would have had.
/// </param>
/// <param name="SecondLength">The number of elements added from the second sequence.</param>
public readonly record struct SequenceChange(int FirstStart, int FirstLength, int SecondStart, int SecondLength);
