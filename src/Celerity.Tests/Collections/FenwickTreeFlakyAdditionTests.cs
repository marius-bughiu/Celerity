using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Numerics;
using System.Reflection;
using System.Runtime.InteropServices;
using Celerity.Collections;

namespace Celerity.Tests.Collections;

/// <summary>
/// <see cref="FenwickTree{T}"/> with a user <see cref="INumber{TSelf}"/> whose addition throws only on a chosen
/// call, so an update can succeed on one pass over the ascent and fail on a second one. The tree must store the
/// values it computed rather than add again, or a throw on the store pass splits the update (#719 review).
/// </summary>
public class FenwickTreeFlakyAdditionTests
{
    [Fact]
    public void Add_ShouldLeaveTreeUnchanged_WhenAdditionThrowsOnALaterCall()
    {
        var tree = new FenwickTree<FlakyNumber>(2);
        var enumerator = tree.GetEnumerator();

        // Adding at index 0 touches cells 1 and 2: two additions. Throwing on the third or fourth call is what a
        // compute-then-recompute update would hit while storing.
        for (int failOn = 1; failOn <= 4; failOn++)
        {
            bool threw = false;
            FlakyNumber.ArmFailureOnCall(failOn);
            try
            {
                tree.Add(0, new FlakyNumber(1m));
            }
            catch (InvalidOperationException)
            {
                threw = true;
            }
            finally
            {
                FlakyNumber.Disarm();
            }

            Assert.Equal(failOn <= 2, threw);
            if (threw)
            {
                Assert.Equal(new[] { 0m, 0m }, tree.Select(n => n.Value).ToArray());
                Assert.True(enumerator.MoveNext()); // a failed add writes nothing, so the enumerator stays valid
                enumerator.Reset();
            }
            else
            {
                // Two additions were enough, so the third and fourth calls are never made and the add lands.
                Assert.Equal(new[] { 1m, 0m }, tree.Select(n => n.Value).ToArray());
                tree.Clear();
                enumerator = tree.GetEnumerator();
            }
        }
    }

    [Fact]
    public void IndexerSet_ShouldLeaveTreeUnchanged_WhenAdditionThrowsPartWayUp()
    {
        var tree = new FenwickTree<FlakyNumber>(new[] { new FlakyNumber(1m), new FlakyNumber(2m), new FlakyNumber(3m), new FlakyNumber(4m) });

        // Setting index 0 reads its current value (prefix-walk additions), then updates cells 1, 2 and 4. Count the
        // additions one set makes, then fail the last of them: the one for cell 4, after cells 1 and 2 have theirs.
        FlakyNumber.CountCalls();
        tree[0] = new FlakyNumber(10m);
        int callsForSet = FlakyNumber.Disarm();
        tree[0] = new FlakyNumber(1m);

        FlakyNumber.ArmFailureOnCall(callsForSet);
        try
        {
            Assert.Throws<InvalidOperationException>(() => tree[0] = new FlakyNumber(10m));
        }
        finally
        {
            FlakyNumber.Disarm();
        }

        Assert.Equal(new[] { 1m, 2m, 3m, 4m }, tree.Select(n => n.Value).ToArray());
    }

    [Fact]
    public void Update_ShouldComputeBeforeItWrites_ExactlyForTypesWhoseAdditionCanThrow()
    {
        // The built-in types that wrap or round keep the one-pass update. Everything else gets the scratch cells.
        AssertWritesDirectly<byte>();
        AssertWritesDirectly<sbyte>();
        AssertWritesDirectly<short>();
        AssertWritesDirectly<ushort>();
        AssertWritesDirectly<char>();
        AssertWritesDirectly<int>();
        AssertWritesDirectly<uint>();
        AssertWritesDirectly<long>();
        AssertWritesDirectly<ulong>();
        AssertWritesDirectly<nint>();
        AssertWritesDirectly<nuint>();
        AssertWritesDirectly<Int128>();
        AssertWritesDirectly<UInt128>();
        AssertWritesDirectly<Half>();
        AssertWritesDirectly<float>();
        AssertWritesDirectly<double>();
        AssertWritesDirectly<NFloat>();

        Assert.NotNull(PendingOf(new FenwickTree<decimal>(4)));
        Assert.NotNull(PendingOf(new FenwickTree<BigInteger>(4)));
        Assert.NotNull(PendingOf(new FenwickTree<FlakyNumber>(4)));

        static void AssertWritesDirectly<T>() where T : struct, INumber<T> => Assert.Null(PendingOf(new FenwickTree<T>(4)));
    }

    private static T[]? PendingOf<T>(FenwickTree<T> tree) where T : struct, INumber<T> =>
        (T[]?)typeof(FenwickTree<T>).GetField("_pending", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(tree);

    [Fact]
    public void Add_ShouldNotRetainTheValuesItComputed_WhetherOrNotItThrows()
    {
        var tree = new FenwickTree<FlakyNumber>(8);
        FlakyNumber[] pending = PendingOf(tree)!;

        // Adding at index 0 touches cells 1, 2, 4 and 8. Fail each of the four additions in turn, then none.
        for (int failOn = 1; failOn <= 5; failOn++)
        {
            FlakyNumber.ArmFailureOnCall(failOn);
            try
            {
                if (failOn <= 4)
                    Assert.Throws<InvalidOperationException>(() => tree.Add(0, new FlakyNumber(1m)));
                else
                    tree.Add(0, new FlakyNumber(1m));
            }
            finally
            {
                FlakyNumber.Disarm();
            }

            Assert.All(pending, cell => Assert.False(cell.HoldsReference));
        }

        Assert.Equal(1m, tree.Total.Value);
    }

    /// <summary>
    /// A number whose <c>+</c> throws on the armed call. The counter is per thread so tests running in parallel do not
    /// see each other's additions. It keeps its <see cref="decimal"/> in a box, so that it holds a reference.
    /// </summary>
    private readonly struct FlakyNumber(decimal value) : INumber<FlakyNumber>
    {
        [ThreadStatic] private static int s_calls;
        [ThreadStatic] private static int s_failOn;
        [ThreadStatic] private static bool s_counting;

        private readonly object? _value = value;

        public decimal Value => _value is decimal number ? number : 0m;

        public bool HoldsReference => _value is not null;

        public static void ArmFailureOnCall(int call) { s_calls = 0; s_failOn = call; s_counting = true; }

        public static void CountCalls() { s_calls = 0; s_failOn = 0; s_counting = true; }

        public static int Disarm() { s_counting = false; s_failOn = 0; return s_calls; }

        public static FlakyNumber operator +(FlakyNumber left, FlakyNumber right)
        {
            if (s_counting && ++s_calls == s_failOn)
                throw new InvalidOperationException("Armed addition failure.");
            return new(left.Value + right.Value);
        }

        public static FlakyNumber operator -(FlakyNumber left, FlakyNumber right) => new(left.Value - right.Value);
        public static FlakyNumber operator *(FlakyNumber left, FlakyNumber right) => new(left.Value * right.Value);
        public static FlakyNumber operator /(FlakyNumber left, FlakyNumber right) => new(left.Value / right.Value);
        public static FlakyNumber operator %(FlakyNumber left, FlakyNumber right) => new(left.Value % right.Value);
        public static FlakyNumber operator -(FlakyNumber value) => new(-value.Value);
        public static FlakyNumber operator +(FlakyNumber value) => value;
        public static FlakyNumber operator ++(FlakyNumber value) => new(value.Value + 1);
        public static FlakyNumber operator --(FlakyNumber value) => new(value.Value - 1);
        public static bool operator ==(FlakyNumber left, FlakyNumber right) => left.Value == right.Value;
        public static bool operator !=(FlakyNumber left, FlakyNumber right) => left.Value != right.Value;
        public static bool operator <(FlakyNumber left, FlakyNumber right) => left.Value < right.Value;
        public static bool operator >(FlakyNumber left, FlakyNumber right) => left.Value > right.Value;
        public static bool operator <=(FlakyNumber left, FlakyNumber right) => left.Value <= right.Value;
        public static bool operator >=(FlakyNumber left, FlakyNumber right) => left.Value >= right.Value;

        public static FlakyNumber One => new(1m);
        public static int Radix => 10;
        public static FlakyNumber Zero => new(0m);
        public static FlakyNumber AdditiveIdentity => Zero;
        public static FlakyNumber MultiplicativeIdentity => One;

        public static FlakyNumber Abs(FlakyNumber value) => new(Math.Abs(value.Value));
        public static bool IsCanonical(FlakyNumber value) => true;
        public static bool IsComplexNumber(FlakyNumber value) => false;
        public static bool IsEvenInteger(FlakyNumber value) => decimal.IsEvenInteger(value.Value);
        public static bool IsFinite(FlakyNumber value) => true;
        public static bool IsImaginaryNumber(FlakyNumber value) => false;
        public static bool IsInfinity(FlakyNumber value) => false;
        public static bool IsInteger(FlakyNumber value) => decimal.IsInteger(value.Value);
        public static bool IsNaN(FlakyNumber value) => false;
        public static bool IsNegative(FlakyNumber value) => decimal.IsNegative(value.Value);
        public static bool IsNegativeInfinity(FlakyNumber value) => false;
        public static bool IsNormal(FlakyNumber value) => value.Value != 0m;
        public static bool IsOddInteger(FlakyNumber value) => decimal.IsOddInteger(value.Value);
        public static bool IsPositive(FlakyNumber value) => decimal.IsPositive(value.Value);
        public static bool IsPositiveInfinity(FlakyNumber value) => false;
        public static bool IsRealNumber(FlakyNumber value) => true;
        public static bool IsSubnormal(FlakyNumber value) => false;
        public static bool IsZero(FlakyNumber value) => value.Value == 0m;
        public static FlakyNumber MaxMagnitude(FlakyNumber x, FlakyNumber y) => new(decimal.MaxMagnitude(x.Value, y.Value));
        public static FlakyNumber MaxMagnitudeNumber(FlakyNumber x, FlakyNumber y) => MaxMagnitude(x, y);
        public static FlakyNumber MinMagnitude(FlakyNumber x, FlakyNumber y) => new(decimal.MinMagnitude(x.Value, y.Value));
        public static FlakyNumber MinMagnitudeNumber(FlakyNumber x, FlakyNumber y) => MinMagnitude(x, y);

        public static FlakyNumber Parse(string s, IFormatProvider? provider) => new(decimal.Parse(s, provider));
        public static FlakyNumber Parse(string s, NumberStyles style, IFormatProvider? provider) => new(decimal.Parse(s, style, provider));
        public static FlakyNumber Parse(ReadOnlySpan<char> s, IFormatProvider? provider) => new(decimal.Parse(s, provider));
        public static FlakyNumber Parse(ReadOnlySpan<char> s, NumberStyles style, IFormatProvider? provider) => new(decimal.Parse(s, style, provider));

        public static bool TryParse([NotNullWhen(true)] string? s, IFormatProvider? provider, out FlakyNumber result)
        {
            bool ok = decimal.TryParse(s, provider, out decimal d);
            result = new(d);
            return ok;
        }

        public static bool TryParse([NotNullWhen(true)] string? s, NumberStyles style, IFormatProvider? provider, out FlakyNumber result)
        {
            bool ok = decimal.TryParse(s, style, provider, out decimal d);
            result = new(d);
            return ok;
        }

        public static bool TryParse(ReadOnlySpan<char> s, IFormatProvider? provider, out FlakyNumber result)
        {
            bool ok = decimal.TryParse(s, provider, out decimal d);
            result = new(d);
            return ok;
        }

        public static bool TryParse(ReadOnlySpan<char> s, NumberStyles style, IFormatProvider? provider, out FlakyNumber result)
        {
            bool ok = decimal.TryParse(s, style, provider, out decimal d);
            result = new(d);
            return ok;
        }

        static bool INumberBase<FlakyNumber>.TryConvertFromChecked<TOther>(TOther value, out FlakyNumber result) => TryFrom(value, out result);
        static bool INumberBase<FlakyNumber>.TryConvertFromSaturating<TOther>(TOther value, out FlakyNumber result) => TryFrom(value, out result);
        static bool INumberBase<FlakyNumber>.TryConvertFromTruncating<TOther>(TOther value, out FlakyNumber result) => TryFrom(value, out result);
        static bool INumberBase<FlakyNumber>.TryConvertToChecked<TOther>(FlakyNumber value, [MaybeNullWhen(false)] out TOther result) => TryTo(value, out result);
        static bool INumberBase<FlakyNumber>.TryConvertToSaturating<TOther>(FlakyNumber value, [MaybeNullWhen(false)] out TOther result) => TryTo(value, out result);
        static bool INumberBase<FlakyNumber>.TryConvertToTruncating<TOther>(FlakyNumber value, [MaybeNullWhen(false)] out TOther result) => TryTo(value, out result);

        private static bool TryFrom<TOther>(TOther value, out FlakyNumber result)
            where TOther : INumberBase<TOther>
        {
            result = new(decimal.CreateChecked(value));
            return true;
        }

        private static bool TryTo<TOther>(FlakyNumber value, [MaybeNullWhen(false)] out TOther result)
            where TOther : INumberBase<TOther>
        {
            result = TOther.CreateChecked(value.Value);
            return true;
        }

        public int CompareTo(object? obj) => obj is FlakyNumber other ? CompareTo(other) : 1;
        public int CompareTo(FlakyNumber other) => Value.CompareTo(other.Value);
        public bool Equals(FlakyNumber other) => Value == other.Value;
        public override bool Equals(object? obj) => obj is FlakyNumber other && Equals(other);
        public override int GetHashCode() => Value.GetHashCode();
        public override string ToString() => Value.ToString(CultureInfo.InvariantCulture);
        public string ToString(string? format, IFormatProvider? formatProvider) => Value.ToString(format, formatProvider);

        public bool TryFormat(Span<char> destination, out int charsWritten, ReadOnlySpan<char> format, IFormatProvider? provider) =>
            Value.TryFormat(destination, out charsWritten, format, provider);
    }
}
