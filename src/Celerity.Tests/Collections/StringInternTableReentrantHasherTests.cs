using Celerity.Collections;
using Celerity.Hashing;
using static Celerity.Tests.Collections.HashTableReentrantCallbackTests;

namespace Celerity.Tests.Collections;

/// <summary>
/// A hasher that changes the <see cref="StringInternTable{THasher}"/> it is hashing for.
///
/// <para>
/// The table used to read its array before it hashed the string passed in, so a string could end up in a slot of the array
/// from before the hasher made the table grow. And it filled a larger array while hashing the strings it held, so it lost
/// what the hasher added meanwhile. If the hasher cleared the table instead, the strings already moved stayed, uncounted,
/// until no slot was vacant and a search for an absent string never ended.
/// </para>
///
/// <para>
/// A change made while the string passed in is being hashed for the search must now be seen, and one made later must make
/// the call throw and leave only what the hasher did.
/// </para>
/// </summary>
public class StringInternTableReentrantHasherTests
{
    // Every string here is a number, and hashes to it.
    private struct NumberHasher : IHashProvider<string>, ISpanHashProvider
    {
        public int Hash(string key) => Hash(key.AsSpan());

        public int Hash(ReadOnlySpan<char> key)
        {
            Callback.Hash();
            return int.Parse(key);
        }
    }

    public enum Change
    {
        AddOne,
        AddMany,
        AddTheSame,
        Clear,
    }

    // Applies the change, and returns the numbers the table should hold after it.
    private static int[] Apply(StringInternTable<NumberHasher> table, Change change)
    {
        int[] added = change switch
        {
            Change.AddOne => [264],
            Change.AddMany => [.. Enumerable.Range(264, 100)],
            Change.AddTheSame => [200],
            _ => [],
        };
        if (change == Change.Clear)
            table.Clear();
        foreach (int id in added)
            table.GetOrAdd(id.ToString());
        return change == Change.Clear ? [] : [1, 2, 3, .. added];
    }

    private static StringInternTable<NumberHasher> CreateFilled(int capacity)
    {
        var table = new StringInternTable<NumberHasher>(capacity);
        for (int id = 1; id <= 3; id++)
            table.GetOrAdd(id.ToString());
        return table;
    }

    private static void AssertHolds(StringInternTable<NumberHasher> table, IEnumerable<int> ids)
    {
        Assert.Equal(ids.Order(), table.Select(int.Parse).Order());
        Assert.Equal(ids.Count(), table.Count);
        Assert.All(ids, id => Assert.True(table.Contains(id.ToString())));
        Assert.False(table.Contains("999"));

        // The table still works: it takes new strings past its next growth, and finds every one again.
        string[] added = [.. Enumerable.Range(2000, 200).Select(id => table.GetOrAdd(id.ToString()))];
        Assert.Equal(ids.Count() + added.Length, table.Count);
        Assert.All(added, text => Assert.Same(text, table.GetOrAdd(text.AsSpan())));
        Assert.All(ids, id => Assert.True(table.TryGet(id.ToString(), out _)));
        Assert.False(table.Contains("999"));
    }

    [Theory]
    [InlineData(Change.AddOne)]
    [InlineData(Change.AddMany)]
    [InlineData(Change.AddTheSame)]
    [InlineData(Change.Clear)]
    public Task AnyCall_WhoseHasherChangesTheTable_SeesTheChange(Change change) =>
        EndsAsync(() =>
        {
            // The hasher adds 264 to a table of 256 slots, where it goes to slot 8. That is where 200 belongs in a table of
            // 64, which this one is when the call begins.
            bool cleared = change == Change.Clear, same = change == Change.AddTheSame;
            Check(t => Assert.Equal("200", t.GetOrAdd("200")), added: 200);
            Check(t => Assert.Equal("200", t.GetOrAdd("200".AsSpan())), added: 200);
            Check(t => Assert.Equal("3", t.GetOrAdd("3")), added: 3);
            Check(t => Assert.Equal("3", t.GetOrAdd("3".AsSpan())), added: 3);
            Check(t => Assert.Equal(!cleared, t.Contains("3")));
            Check(t => Assert.Equal(same, t.Contains("200")));
            Check(t => Assert.Equal(!cleared && !same, t.Contains("264")));
            Check(t => Assert.Equal(!cleared && !same, t.TryGet("264", out _)));

            void Check(Action<StringInternTable<NumberHasher>> call, int? added = null)
            {
                StringInternTable<NumberHasher> table = CreateFilled(64);
                int[] expected = [];
                Callback.OnHash(1, () => expected = Apply(table, change));

                call(table);

                Assert.True(Callback.Disarm());
                AssertHolds(table, added is int id ? expected.Union([id]) : expected);
            }
        });

    [Theory]
    [InlineData(Change.AddOne)]
    [InlineData(Change.AddMany)]
    [InlineData(Change.AddTheSame)]
    [InlineData(Change.Clear)]
    public Task GrowingAdd_WhoseHasherChangesTheTable_ThrowsAndKeepsOnlyThatChange(Change change) =>
        EndsAsync(() =>
        {
            // The new string is hashed to look for it, and again once the table must grow. Then come the three it holds.
            for (int n = 2; n <= 5; n++)
            {
                Check(n, t => t.GetOrAdd("200"));
                Check(n, t => t.GetOrAdd("200".AsSpan()));
            }

            void Check(int n, Action<StringInternTable<NumberHasher>> add)
            {
                StringInternTable<NumberHasher> table = CreateFilled(4);
                int[] expected = [];
                Callback.OnHash(n, () => expected = Apply(table, change));

                Assert.Throws<InvalidOperationException>(() => add(table));

                Assert.True(Callback.Disarm());
                AssertHolds(table, expected);
            }
        });

    [Fact]
    public Task GrowingAdd_WhoseHasherClearsTheTable_LeavesRoomToEndASearchAt() =>
        EndsAsync(() =>
        {
            // The hasher clears the table when the last of the three strings is about to move to the larger one.
            StringInternTable<NumberHasher> table = CreateFilled(4);
            Callback.OnHash(5, table.Clear);
            Record.Exception(() => table.GetOrAdd("4"));
            Assert.True(Callback.Disarm());

            // By its own count, the table has room for these four without growing. With the uncounted strings it was full.
            for (int id = 5; id <= 8; id++)
                table.GetOrAdd(id.ToString());

            Assert.False(table.Contains("9"));
        });
}
