namespace Celerity.Collections;

/// <summary>
/// A collection that counts its changes, so that <see cref="SetOperations"/> can tell whether an element's <c>Equals</c>
/// or hash code changed it. See <see cref="CallbackGuard"/>.
/// </summary>
internal interface IVersioned
{
    /// <summary>Gets a number that every change to the collection moves on.</summary>
    int Version { get; }
}
