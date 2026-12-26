namespace Celerity.Sentinel.Tests;

/// <summary>
/// A key whose own equality changes the <see cref="AbuseTracker{TKey, THasher}"/> that a merge is writing to (#763).
/// </summary>
public class AbuseTrackerReentrantCallbackTests
{
    // Every key hashes to 0, like the default one, so the offender sketch also compares each key with that. This runs
    // before its search, where it does not look for changes.
    [Fact]
    public void Merge_EqualsClearsTheTracker_ThrowsAtEveryComparison()
    {
        int n = 1;
        for (; ; n++)
        {
            AbuseTracker<Key, ZeroHasher> target = Create(1);
            AbuseTracker<Key, ZeroHasher> other = Create(5);

            Key.OnEquals(n, target.Clear);
            Exception? thrown = Record.Exception(() => target.Merge(other));
            if (!Key.Disarm())
            {
                Assert.Null(thrown);
                Assert.Equal(18, target.TotalObservations);
                break;
            }

            Assert.IsType<InvalidOperationException>(thrown);
            Assert.Equal(15, other.TotalObservations);
        }

        Assert.True(n > 6, $"only {n - 1} comparisons");
    }

    // Observes keys 1, 2 and 3, `times` times each.
    private static AbuseTracker<Key, ZeroHasher> Create(int times)
    {
        var tracker = new AbuseTracker<Key, ZeroHasher>(new AbuseTrackerOptions { OffenderCapacity = 8 });
        for (int i = 0; i < 3 * times; i++)
            tracker.Observe(new Key(i % 3 + 1));
        return tracker;
    }

    private readonly struct Key(int id) : IEquatable<Key>
    {
        [ThreadStatic]
        private static int s_left;

        [ThreadStatic]
        private static Action? s_action;

        private readonly int _id = id;

        public static void OnEquals(int n, Action action) => (s_left, s_action) = (n, action);

        // Returns whether the action ran.
        public static bool Disarm()
        {
            bool ran = s_action is null;
            (s_left, s_action) = (0, null);
            return ran;
        }

        public bool Equals(Key other)
        {
            if (s_left > 0 && --s_left == 0)
            {
                Action action = s_action!;
                s_action = null;
                action();
            }
            return _id == other._id;
        }

        public override bool Equals(object? obj) => obj is Key other && Equals(other);

        public override int GetHashCode() => _id;
    }

    private struct ZeroHasher : IHashProvider<Key>
    {
        public int Hash(Key key) => 0;
    }
}
