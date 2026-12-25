using Celerity.Primitives;

namespace Celerity.Tests.Statistics;

/// <summary>
/// A seeded generator of which one chosen draw throws instead. The struct is only a handle on a
/// shared <see cref="State"/>, so a test can reach the copy a sampler holds: to choose the draw that
/// fails, to run code during a draw, and to put the generator back to where an operation began.
/// </summary>
internal readonly struct FlakyRandom(FlakyRandom.State state) : IRandomSource
{
    public ulong NextUInt64()
    {
        state.OnDraw?.Invoke();

        if (state.Draws == state.FailAt)
        {
            state.FailAt = -1;
            throw new NoEntropyException();
        }

        state.Draws++;
        return state.Generator.NextUInt64();
    }

    internal sealed class State(ulong seed)
    {
        public Pcg32 Generator = new(seed);

        /// <summary>How many draws have succeeded.</summary>
        public int Draws;

        /// <summary>The draw that throws, counted from zero, or -1 for none. It throws once.</summary>
        public int FailAt = -1;

        /// <summary>Runs at the start of every draw.</summary>
        public Action? OnDraw;

        public (Pcg32 Generator, int Draws) Position
        {
            get => (Generator, Draws);
            set => (Generator, Draws) = value;
        }
    }

    internal sealed class NoEntropyException : Exception;
}
