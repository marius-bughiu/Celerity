using Celerity.Collections;
using Celerity.Hashing;

namespace Celerity.Tests.Collections;

/// <summary>
/// Worst-case hashing tests for <see cref="XorFilter{T,THasher}"/>. Unlike the open-addressed collections an
/// xor filter has no probe chain, so a degenerate hasher does not stress a collision run — instead it
/// collapses distinct elements onto the same 64-bit key, which the constructor's set-dedupe folds into a
/// single represented entry. The no-false-negatives guarantee must survive that folding, and construction
/// must still converge.
/// </summary>
public class XorFilterCollisionTests
{
    // Maps every value to the same base hash, so every element shares one 64-bit key.
    private struct ConstantHasher : IHashProvider<int>
    {
        public int Hash(int key) => 0;
    }

    // Maps every value to the same negative constant, exercising the (uint) cast + avalanche.
    private struct NegativeConstantHasher : IHashProvider<int>
    {
        public int Hash(int key) => int.MinValue;
    }

    [Fact]
    public void ConstantHasher_CollapsesToOneKey_ButNoFalseNegatives()
    {
        var filter = new XorFilter<int, ConstantHasher>(new[] { 1, 2, 3, 4, 5 });

        // All five elements hash identically, so the filter represents a single distinct key.
        Assert.Equal(1, filter.Count);

        // Every original element still tests present (they are indistinguishable from the one key).
        for (int i = 1; i <= 5; i++)
            Assert.True(filter.Contains(i), $"false negative under constant hasher for {i}");

        // And so does any other element sharing the constant hash — graceful degradation, not a failure.
        Assert.True(filter.Contains(99999));
    }

    [Fact]
    public void NegativeConstantBaseHash_ConstructsAndRoundTrips()
    {
        var filter = new XorFilter<int, NegativeConstantHasher>(new[] { 5, 6, 7 });
        Assert.Equal(1, filter.Count); // all collapse
        Assert.True(filter.Contains(5));
        Assert.True(filter.Contains(6));
    }

    [Fact]
    public void EmptyConstantHasherFilter_ReportsAbsent()
    {
        var filter = new XorFilter<int, ConstantHasher>(Array.Empty<int>());
        Assert.Equal(0, filter.Count);
        Assert.False(filter.Contains(0));
        Assert.False(filter.Contains(123));
    }

    [Fact]
    public void ManyElements_ConstructAndRoundTripWithAWeakHasher()
    {
        // The naive Wang fold is a weak hasher; the 64-bit avalanche in the filter must still spread the keys
        // across the three segments well enough to peel a large set.
        var source = Enumerable.Range(0, 10_000).Select(i => i * 3).ToArray();
        var filter = new XorFilter<int, Int32WangNaiveHasher>(source);

        Assert.Equal(source.Length, filter.Count);
        foreach (int v in source)
            Assert.True(filter.Contains(v), $"false negative for {v}");
    }

    [Fact]
    public void Constructor_ShouldThrow_WhenEverySeedInTheBudgetIsStalledByAPlantedPair()
    {
        // Regression for #677. The seed schedule is fixed, so a source can be built to stall all of it: for
        // each of the 1,024 seeds, plant a pair of keys whose mixed hashes differ only in bit 12. Bit 12 is
        // read by the first slot's lane alone, and only at a weight (4,096) far below one slot's width of that
        // lane, so a pair whose first slots agree shares all three slots under its own seed. Neither key can
        // then reach degree one, and that seed's peel stalls.
        //
        // The identity Hash64 makes each element's key the value itself, so a key is chosen by inverting the
        // filter's mix: key = Unmix(hash) ^ seed. This pins the seed schedule, the mix and the slot layout, so
        // a change to any of them retires the case (the slot check below fails first).
        const int Attempts = 1024;
        const int PlantedBit = 1 << 12;

        // 2,048 keys: arrayLength = 32 + ceil(1.23 · 2048) = 2,552, so each segment is 850 slots.
        int blockLength = (32 + (int)Math.Ceiling(1.23 * (2 * Attempts))) / 3;
        Assert.Equal(850, blockLength);

        var rng = new Random(677);
        var keys = new List<long>(2 * Attempts);
        ulong seed = 0x726b2b9d438b9d4dUL;
        for (int attempt = 0; attempt < Attempts; attempt++)
        {
            ulong hash;
            do
            {
                hash = (ulong)rng.NextInt64() & ~(ulong)PlantedBit;
            }
            while (Slots(hash, blockLength) != Slots(hash | PlantedBit, blockLength));

            keys.Add((long)(Unmix(hash) ^ seed));
            keys.Add((long)(Unmix(hash | PlantedBit) ^ seed));
            seed = Mix(seed + 0x9E3779B97F4A7C15UL);
        }

        Assert.Equal(2 * Attempts, keys.Distinct().Count());

        // An unplanted source of the same size builds, and its store confirms the segment width above.
        var control = new XorFilter<long, IdentityHash64Hasher>(Enumerable.Range(0, 2 * Attempts).Select(i => (long)i));
        Assert.Equal(3 * blockLength, control.SlotCount);

        var error = Assert.Throws<InvalidOperationException>(
            () => new XorFilter<long, IdentityHash64Hasher>(keys));
        Assert.Contains("failed to converge", error.Message);

        // Drop the first pair and the first seed has nothing planted in it, so the rest of the source builds.
        var filter = new XorFilter<long, IdentityHash64Hasher>(keys.Skip(2));
        Assert.Equal(2 * Attempts - 2, filter.Count);
        foreach (long key in keys.Skip(2))
            Assert.True(filter.Contains(key), $"false negative for planted key {key}");
    }

    // A 64-bit hasher whose key is the element itself, so a test can choose an element's hash exactly.
    private struct IdentityHash64Hasher : IHashProvider<long>, IHashProvider64<long>
    {
        public int Hash(long key) => (int)key;

        public ulong Hash64(long key) => (ulong)key;
    }

    // The filter's three slots for a mixed hash: the low 32 bits of the hash rotated left by 0, 21 and 42,
    // each reduced into its segment by Lemire's multiply-shift.
    private static (int, int, int) Slots(ulong h, int blockLength)
    {
        static int Reduce(uint x, int n) => (int)(((ulong)x * (ulong)n) >> 32);

        return (
            Reduce((uint)h, blockLength),
            Reduce((uint)System.Numerics.BitOperations.RotateLeft(h, 21), blockLength) + blockLength,
            Reduce((uint)System.Numerics.BitOperations.RotateLeft(h, 42), blockLength) + 2 * blockLength);
    }

    // The filter's mix (Murmur3 fmix64) and its inverse. x ^= x >> 33 is its own inverse, and each multiply
    // is undone by the constant's inverse modulo 2^64.
    private static ulong Mix(ulong x)
    {
        x ^= x >> 33;
        x *= 0xFF51AFD7ED558CCDUL;
        x ^= x >> 33;
        x *= 0xC4CEB9FE1A85EC53UL;
        x ^= x >> 33;
        return x;
    }

    private static ulong Unmix(ulong x)
    {
        x ^= x >> 33;
        x *= InverseModulo64(0xC4CEB9FE1A85EC53UL);
        x ^= x >> 33;
        x *= InverseModulo64(0xFF51AFD7ED558CCDUL);
        x ^= x >> 33;
        return x;
    }

    // Newton's iteration for the inverse of an odd number modulo 2^64; each step doubles the correct bits.
    private static ulong InverseModulo64(ulong a)
    {
        ulong inverse = a;
        for (int i = 0; i < 5; i++)
            inverse *= 2 - a * inverse;
        return inverse;
    }
}
