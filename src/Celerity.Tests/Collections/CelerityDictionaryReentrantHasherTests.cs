using Celerity.Collections;
using Celerity.Hashing;

namespace Celerity.Tests.Collections;

/// <summary>
/// A hasher that adds entries to the <see cref="CelerityDictionary{TKey, TValue, THasher}"/> it is hashing for, while the
/// table is rebuilt at another size. The new table is a copy that lacks some of them, so putting it in place would lose
/// them (#729). The call throws instead and leaves only what the hasher did.
/// </summary>
public class CelerityDictionaryReentrantHasherTests
{
    public enum Call
    {
        Add,
        Set,
        EnsureCapacity,
        TrimExcess,
    }

    // Runs an action during the Nth hash from the moment it is armed. A value-type key's Equals also tells the table
    // which slots are vacant, so it can stop a search for one that would never end.
    private readonly struct Key(int id) : IEquatable<Key>
    {
        private static int s_remaining;
        private static int s_equalsLeft;
        private static Action? s_action;

        private readonly int _id = id;

        public static void Arm(int n, Action action) => (s_remaining, s_action, s_equalsLeft) = (n, action, 10_000);

        // Returns whether the action ran.
        public static bool Disarm()
        {
            bool ran = s_remaining == 0;
            (s_remaining, s_equalsLeft) = (0, int.MaxValue);
            return ran;
        }

        public bool Equals(Key other)
        {
            if (--s_equalsLeft < 0)
                throw new TimeoutException("Still looking for a vacant slot.");

            return other._id == _id;
        }

        public override bool Equals(object? obj) => obj is Key other && Equals(other);

        public override int GetHashCode()
        {
            if (s_remaining > 0 && --s_remaining == 0)
                s_action!();
            return _id;
        }
    }

    [Theory]
    [InlineData(Call.Add)]
    [InlineData(Call.Set)]
    [InlineData(Call.EnsureCapacity)]
    [InlineData(Call.TrimExcess)]
    public void HasherThatAddsEntries_WhileTheTableIsRebuilt_MakesTheCallThrow_AndKeepsThem(Call call)
    {
        // Twelve entries fill a table of 16 to its limit, so adding one rebuilds it. An add hashes its key twice first. A
        // trim to three entries builds a table of four slots, which the three that the hasher adds would overfill.
        Key.Disarm();
        bool isAdd = call is Call.Add or Call.Set;
        int count = call == Call.TrimExcess ? 3 : 12;
        int hashesBefore = isAdd ? 2 : 0;
        for (int n = 1; n <= count; n++)
        {
            var dictionary = new CelerityDictionary<Key, int, DefaultHasher<Key>>();
            for (int id = 1; id <= count; id++)
                dictionary.Add(new Key(id), id);

            Key.Arm(hashesBefore + n, () =>
            {
                for (int id = 101; id <= 103; id++)
                    dictionary.Add(new Key(id), id);
            });
            Assert.Throws<InvalidOperationException>(() =>
            {
                switch (call)
                {
                    case Call.Add: dictionary.Add(new Key(50), 50); break;
                    case Call.Set: dictionary[new Key(50)] = 50; break;
                    case Call.EnsureCapacity: dictionary.EnsureCapacity(100); break;
                    default: dictionary.TrimExcess(); break;
                }
            });

            Assert.True(Key.Disarm());
            Assert.Equal(count + 3, dictionary.Count);
            Assert.False(dictionary.ContainsKey(new Key(50)));
            Assert.Equal(
                Enumerable.Range(1, count).Concat([101, 102, 103]),
                dictionary.Select(entry => entry.Value).Order());
            foreach (int id in Enumerable.Range(1, count).Concat([101, 102, 103]))
                Assert.Equal(id, dictionary[new Key(id)]);

            // The table still rebuilds once the hasher behaves.
            dictionary.EnsureCapacity(200);
            dictionary.TrimExcess();
            Assert.True(dictionary.Remove(new Key(102)));
            Assert.Equal(count + 2, dictionary.Count);
        }
    }
}
