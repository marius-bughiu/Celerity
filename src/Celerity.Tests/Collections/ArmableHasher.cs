using Celerity.Hashing;

namespace Celerity.Tests.Collections;

/// <summary>
/// The exception <see cref="HasherCountdown"/> throws, so a test can tell an armed throw from any other failure.
/// </summary>
internal sealed class ArmedHasherException : Exception
{
    public ArmedHasherException() : base("Armed hasher.") { }
}

/// <summary>
/// A countdown for exception-safety tests: armed with <c>n</c>, it makes the <c>n</c>-th hasher call after
/// arming throw <see cref="ArmedHasherException"/>. A pure hasher can never throw on a key it has already
/// hashed, so only a stateful one like this can fail a mutation partway through.
/// </summary>
/// <remarks>
/// xUnit runs one class's tests one at a time, but other classes run in parallel on other threads;
/// [ThreadStatic] keeps the countdown private to the running test.
/// </remarks>
internal static class HasherCountdown
{
    [ThreadStatic]
    private static int s_remaining;

    [ThreadStatic]
    private static int s_calls;

    public static void Arm(int calls)
    {
        s_remaining = calls;
        s_calls = 0;
    }

    /// <summary>Disarms the countdown and returns how many hasher calls were made since it was armed.</summary>
    public static int Disarm()
    {
        s_remaining = 0;
        return s_calls;
    }

    public static void Tick()
    {
        s_calls++;
        if (s_remaining > 0 && --s_remaining == 0)
            throw new ArmedHasherException();
    }
}

/// <summary>
/// An <see cref="int"/> hasher that ticks <see cref="HasherCountdown"/> on every call. Keys <c>6m</c> …
/// <c>6m + 5</c> share every hash bit, so each run of six collides in any table size: an open-addressed
/// index gets long clusters, and a chained one long chains. The multiplicative spread scatters the runs.
/// </summary>
internal struct ArmableIntHasher : IHashProvider<int>
{
    public int Hash(int key)
    {
        HasherCountdown.Tick();
        return (int)((uint)(key / 6) * 2654435761u);
    }
}
