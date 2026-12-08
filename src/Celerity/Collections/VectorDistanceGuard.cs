using System.Diagnostics.CodeAnalysis;

namespace Celerity.Collections;

/// <summary>The shared argument check of the <see cref="IVectorDistance"/> implementations.</summary>
internal static class VectorDistanceGuard
{
    [DoesNotReturn]
    internal static void ThrowLengthMismatch() =>
        throw new ArgumentException("The two vectors must have the same length.");
}
