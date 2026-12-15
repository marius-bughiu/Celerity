using Celerity.Collections;

namespace Celerity.Tests.Collections;

/// <summary>
/// A hasher that throws partway through <see cref="TopKSketch{T, THasher}.Add(T, long)"/> must leave the sketch
/// exactly as it was (#718's class).
///
/// <para>
/// <c>Add</c> used to raise <see cref="TopKSketch{T, THasher}.TotalCount"/> before its first hasher call, and to
/// repoint its element index after writing the heap, hashing each moved monitor's element again: per swap of a
/// sift, and when an evicted monitor's slot went to a newcomer. A throw on any of those calls inflated
/// <c>TotalCount</c>, or left <c>TryGetCount</c> disagreeing with <c>GetTopK</c> and the heap order broken, so a
/// later eviction could drop a monitor that was not the minimum.
/// </para>
///
/// <para>
/// The driver runs a seeded stream of adds, single and weighted, with the odd <c>Clear</c>. It attempts each
/// call with the hasher armed to throw on its 1st, 2nd, 3rd, … call until one attempt completes. A twin sketch
/// driven only by the calls that completed, with the hasher disarmed, is the model. After a failed attempt the
/// sketch must equal it: <c>TotalCount</c>, <c>Count</c>, <c>GetTopK</c> in order, and every element's count and
/// error, which must also agree with <c>GetTopK</c>. Every <c>Add</c> must make at most one hasher call, so it has
/// nothing left to fail once it starts changing the sketch.
/// </para>
/// </summary>
public class TopKSketchThrowingHasherTests
{
    private const int Capacity = 6;
    private const int KeySpan = 40;
    private const int Steps = 1500;

    private static Action<TopKSketch<int, ArmableIntHasher>> PickStep(Random random, out string what)
    {
        // A few heavy elements and a long tail, so the stream both repeats monitored elements and evicts.
        int key = random.Next(4) == 0 ? random.Next(6) : random.Next(KeySpan);
        int roll = random.Next(200);
        if (roll == 0)
        {
            what = "Clear()";
            return s => s.Clear();
        }

        if (roll < 60)
        {
            long count = random.Next(1, 6);
            what = $"Add({key}, {count})";
            return s => s.Add(key, count);
        }

        what = $"Add({key})";
        return s => s.Add(key);
    }

    private static string Show(IEnumerable<TopKEntry<int>> entries) =>
        string.Join(" ", entries.Select(e => $"{e.Element}:{e.Count}±{e.Error}"));

    // Runs with the hasher disarmed: the lookups below call it too.
    private static void AssertSameAsTwin(TopKSketch<int, ArmableIntHasher> sketch, TopKSketch<int, ArmableIntHasher> twin, string context)
    {
        Assert.True(sketch.TotalCount == twin.TotalCount, $"{context}: TotalCount {sketch.TotalCount}, expected {twin.TotalCount}");
        Assert.True(sketch.Count == twin.Count, $"{context}: Count {sketch.Count}, expected {twin.Count}");

        TopKEntry<int>[] actual = sketch.GetTopK();
        TopKEntry<int>[] expected = twin.GetTopK();
        Assert.True(expected.SequenceEqual(actual), $"{context}: top-k [{Show(actual)}], expected [{Show(expected)}]");

        foreach (TopKEntry<int> entry in actual)
        {
            Assert.True(sketch.TryGetCount(entry.Element, out long count, out long error) && count == entry.Count && error == entry.Error,
                $"{context}: TryGetCount({entry.Element}) disagrees with GetTopK's {entry.Count}±{entry.Error}");
        }

        for (int key = 0; key < KeySpan; key++)
        {
            bool found = sketch.TryGetCount(key, out long count, out long error);
            bool wanted = twin.TryGetCount(key, out long expectedCount, out long expectedError);
            Assert.True(found == wanted && count == expectedCount && error == expectedError,
                $"{context}: TryGetCount({key}) gave {found} {count}±{error}, expected {wanted} {expectedCount}±{expectedError}");
        }
    }

    [Fact]
    public void ThrowingHasher_LeavesTheSketchAsItWas()
    {
        var sketch = new TopKSketch<int, ArmableIntHasher>(Capacity);
        var twin = new TopKSketch<int, ArmableIntHasher>(Capacity);
        var random = new Random(20261215);
        int failures = 0;

        for (int step = 0; step < Steps; step++)
        {
            Action<TopKSketch<int, ArmableIntHasher>> act = PickStep(random, out string what);

            for (int n = 1; ; n++)
            {
                HasherCountdown.Arm(n);
                bool threw = false;
                int calls;
                try
                {
                    act(sketch);
                }
                catch (ArmedHasherException)
                {
                    threw = true;
                }
                finally
                {
                    calls = HasherCountdown.Disarm();
                }

                if (threw)
                {
                    failures++;
                    AssertSameAsTwin(sketch, twin, $"step {step}: {what} threw on hasher call {n}");
                    continue;
                }

                act(twin);
                AssertSameAsTwin(sketch, twin, $"step {step}: {what} completed after {n - 1} failed attempts");

                // The call's one hasher call comes before it changes anything, so no attempt can fail later.
                Assert.True(calls <= 1, $"step {step}: {what} made {calls} hasher calls");
                break;
            }
        }

        Assert.True(failures >= Steps / 2, $"only {failures} attempts threw");
    }
}
