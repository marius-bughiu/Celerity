using System.Reflection;
using Celerity.Statistics;

namespace Celerity.Tests.Statistics;

/// <summary>
/// Issue #749: a value's <c>CompareTo</c> is the caller's code. One that threw during
/// <see cref="RollingQuantile{T}.Add(T)"/> left a value in the window twice or a heap out of order, and
/// later quantiles were wrong without any further error.
/// </summary>
public class RollingQuantileThrowingComparisonTests
{
    public static TheoryData<int, double> Shapes
    {
        get
        {
            var shapes = new TheoryData<int, double>();
            foreach (int window in new[] { 1, 2, 3, 8, 21 })
            {
                foreach (double quantile in new[] { 0d, 0.3d, 0.5d, 0.95d, 1d })
                {
                    shapes.Add(window, quantile);
                }
            }

            return shapes;
        }
    }

    [Theory]
    [MemberData(nameof(Shapes))]
    public void Add_ShouldLeaveTheWindowAsItWas_WhenAnyComparisonThrows(int window, double quantile)
    {
        var comparisons = new Comparisons();
        Check(value => new Reading(value, comparisons));
        Check(value => new ReadingStruct(value, comparisons));

        void Check<T>(Func<int, T> create) where T : IComparable<T>
        {
            var rolling = new RollingQuantile<T>(window, quantile);
            var oracle = new SortedWindow<T>(window, quantile);
            var random = new Random(window);
            int thrown = 0;

            for (int i = 0; i < (window * 4) + 5; i++)
            {
                // Every comparison of this Add throws in turn, until one attempt has none left to throw from.
                T value = create(random.Next(8));
                while (!TryAdd(rolling, value, comparisons, () => throw new ComparisonFailedException()))
                {
                    thrown++;
                    oracle.AssertMatches(rolling);
                }

                oracle.Add(value);
                oracle.AssertMatches(rolling);
            }

            Assert.Equal(window > 1, thrown > 0);
        }
    }

    public enum WindowChange
    {
        AddOne,
        Clear,

        // The last two leave as many values in the window as there were.
        ClearAndRefill,
        AddAWholeWindow,
    }

    [Theory]
    [MemberData(nameof(Shapes))]
    public void Add_ShouldThrow_WhenAComparisonChangesTheWindow(int window, double quantile)
    {
        var comparisons = new Comparisons();
        foreach (WindowChange change in Enum.GetValues<WindowChange>())
        {
            Check(value => new Reading(value, comparisons), change);
            Check(value => new ReadingStruct(value, comparisons), change);
        }

        void Check<T>(Func<int, T> create, WindowChange change) where T : IComparable<T>
        {
            for (int length = 0; length <= window * 2; length++)
            {
                bool more = true;
                for (int at = 0; more; at++)
                {
                    var rolling = new RollingQuantile<T>(window, quantile);
                    var oracle = new SortedWindow<T>(window, quantile);
                    var random = new Random(length);

                    void AddToBoth(T value)
                    {
                        rolling.Add(value);
                        oracle.Add(value);
                    }

                    void Change()
                    {
                        int adds = change switch
                        {
                            WindowChange.AddOne => 1,
                            WindowChange.Clear => 0,
                            WindowChange.ClearAndRefill => rolling.Count,
                            _ => window,
                        };

                        if (change is WindowChange.Clear or WindowChange.ClearAndRefill)
                        {
                            rolling.Clear();
                            oracle.Clear();
                        }

                        for (int i = 0; i < adds; i++)
                        {
                            AddToBoth(create(3 + i));
                        }
                    }

                    for (int i = 0; i < length; i++)
                    {
                        AddToBoth(create(random.Next(8)));
                    }

                    // The window keeps what the comparison left in it; only the value it was called for is missing.
                    T value = create(random.Next(8));
                    comparisons.Arm(at, Change);
                    Exception? exception = Record.Exception(() => rolling.Add(value));
                    comparisons.Disarm();

                    more = comparisons.Fired;
                    if (more)
                    {
                        Assert.IsType<InvalidOperationException>(exception);
                    }
                    else
                    {
                        Assert.Null(exception);
                        oracle.Add(value);
                    }

                    oracle.AssertMatches(rolling);
                    for (int i = 0; i < window * 2; i++)
                    {
                        AddToBoth(create(random.Next(8)));
                        oracle.AssertMatches(rolling);
                    }
                }
            }
        }
    }

    [Fact]
    public void Add_ShouldSucceed_WhenAComparisonHandlesAnAddThatFailed()
    {
        // The inner Add throws and leaves the window as it was, so the outer one has nothing to object to.
        var comparisons = new Comparisons();
        var rolling = new RollingQuantile<Reading>(3, 0.5d);
        rolling.Add([new Reading(1, comparisons), new Reading(2, comparisons), new Reading(3, comparisons)]);

        comparisons.Arm(0, () =>
        {
            comparisons.Arm(0, () => throw new ComparisonFailedException());
            Assert.Throws<ComparisonFailedException>(() => rolling.Add(new Reading(9, comparisons)));
        });
        rolling.Add(new Reading(4, comparisons));

        Assert.True(comparisons.Fired);
        Assert.Equal(3, rolling.Count);
        Assert.Equal(3, rolling.Value.Value);
    }

    [Fact]
    public void AddSpan_ShouldKeepTheValuesBeforeTheOneThatThrew()
    {
        var comparisons = new Comparisons();
        Reading[] values = [.. new[] { 5, 1, 4 }.Select(value => new Reading(value, comparisons))];
        var rolling = new RollingQuantile<Reading>(5, 0.5d);

        comparisons.Arm(1, () => throw new ComparisonFailedException()); // the first value compares with nothing
        Assert.Throws<ComparisonFailedException>(() => rolling.Add(values));

        Assert.Equal(2, rolling.Count);
        Assert.Equal(1, rolling.Value.Value);
    }

    [Fact]
    public void BuiltInTypes_ShouldMoveValuesWhileComparing_AndStillMatchASortedWindow()
    {
        // Comparing these cannot throw, so their entries move while the resting place is still being looked for.
        Check(value => (sbyte)value);
        Check(value => (byte)value);
        Check(value => (short)value);
        Check(value => (ushort)value);
        Check(value => value);
        Check(value => (uint)value);
        Check(value => (long)value);
        Check(value => (ulong)value);
        Check(value => (nint)value);
        Check(value => (nuint)value);
        Check(value => value / 4f);
        Check(value => value / 4d);
        Check(value => (char)('a' + value));
        Check(value => value > 3);
        Check(value => value / 4m);
        Check(value => (Half)value);
        Check(value => (Int128)value);
        Check(value => (UInt128)value);
        Check(value => TimeSpan.FromSeconds(value));
        Check(value => new DateTime(2026, 1, 1).AddDays(value));
        Check(value => new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero).AddDays(value));
        Check(value => new DateOnly(2026, 1, 1).AddDays(value));
        Check(value => new TimeOnly(value, 0));

        Assert.False(MovesWhileComparing<string>());
        Assert.False(MovesWhileComparing<Reading>());
        Assert.False(MovesWhileComparing<ReadingStruct>());
        Assert.False(MovesWhileComparing<(int, Reading)>());
        Assert.False(MovesWhileComparing<(int, int)>());

        static void Check<T>(Func<int, T> create) where T : IComparable<T>
        {
            Assert.True(MovesWhileComparing<T>(), typeof(T).Name);

            var rolling = new RollingQuantile<T>(9, 0.4d);
            var oracle = new SortedWindow<T>(9, 0.4d);
            var random = new Random(9);
            for (int i = 0; i < 60; i++)
            {
                T value = create(random.Next(8));
                rolling.Add(value);
                oracle.Add(value);
                oracle.AssertMatches(rolling);
            }
        }

        static bool MovesWhileComparing<T>() where T : IComparable<T> =>
            (bool)typeof(RollingQuantile<T>)
                .GetProperty("CompareCannotThrow", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
    }

    // Runs the callback in place of the next comparison that no earlier attempt at this Add got to.
    private static bool TryAdd<T>(RollingQuantile<T> rolling, T value, Comparisons comparisons, Action callback)
        where T : IComparable<T>
    {
        comparisons.Arm(comparisons.Next, callback);
        try
        {
            rolling.Add(value);
            comparisons.Next = 0;
            return true;
        }
        catch (ComparisonFailedException)
        {
            comparisons.Next++;
            return false;
        }
        finally
        {
            comparisons.Disarm();
        }
    }

    private sealed class ComparisonFailedException : Exception;

    // Shared by the values of one test: counts their comparisons, and runs a callback at the chosen one.
    private sealed class Comparisons
    {
        private Action? _callback;
        private int _left;

        public int Next { get; set; }

        public bool Fired { get; private set; }

        public void Arm(int at, Action callback) => (_left, _callback, Fired) = (at, callback, false);

        public void Disarm() => _callback = null;

        public void Count()
        {
            if (_callback is { } callback && _left-- == 0)
            {
                _callback = null;
                Fired = true;
                callback();
            }
        }
    }

    private sealed record Reading(int Value, Comparisons Comparisons) : IComparable<Reading>
    {
        public int CompareTo(Reading? other)
        {
            Comparisons.Count();
            return other is null ? 1 : Value.CompareTo(other.Value);
        }
    }

    private readonly record struct ReadingStruct(int Value, Comparisons Comparisons) : IComparable<ReadingStruct>
    {
        public int CompareTo(ReadingStruct other)
        {
            // Fails for a default value, which no test adds: an Add must not go on comparing in a cleared window.
            Comparisons.Count();
            return Value.CompareTo(other.Value);
        }
    }

    // The obvious way to do it: the window in arrival order, sorted for every read.
    private sealed class SortedWindow<T>(int window, double quantile) where T : IComparable<T>
    {
        private readonly Queue<T> _values = new();

        public void Add(T value)
        {
            _values.Enqueue(value);
            if (_values.Count > window)
            {
                _values.Dequeue();
            }
        }

        public void Clear() => _values.Clear();

        public void AssertMatches(RollingQuantile<T> rolling)
        {
            Assert.Equal(_values.Count, rolling.Count);
            Assert.Equal(_values.Count > 0, rolling.TryGetValue(out T value));
            if (_values.Count > 0)
            {
                T[] sorted = [.. _values.Order()];
                Assert.Equal(sorted[(int)(quantile * (sorted.Length - 1))], value);
            }
        }
    }
}
