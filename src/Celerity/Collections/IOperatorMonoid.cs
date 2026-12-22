namespace Celerity.Collections;

/// <summary>
/// Marks the library's own monoids whose <see cref="IMonoid{T}.Combine"/> only applies operators of <c>T</c>. Over a
/// primitive <c>T</c> such a fold cannot throw, so <see cref="SegmentTree{T, TMonoid}"/> need not be able to undo a
/// half-finished update. Internal, because a caller's monoid that claimed this wrongly would corrupt the tree.
/// </summary>
internal interface IOperatorMonoid;
