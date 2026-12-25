using Celerity.Hashing;
using Xunit.Sdk;

namespace Celerity.Tests.Collections;

/// <summary>
/// Runs an operation on a collection while one of its callbacks, a hasher or a key's <c>Equals</c>, changes that very
/// collection, and compares the outcome with a twin that never sees a change in the middle of a call.
///
/// <para>
/// The callback runs at the 1st, 2nd, 3rd, … hash or comparison of the operation in turn, until there is none left. Each
/// time, the call must do one of two things. Either it throws <see cref="InvalidOperationException"/> and the collection
/// holds exactly what the callback made of it, or it returns what the same call returns on a twin the callback had changed
/// beforehand, and leaves the same contents. Everything else is a mixture of the two states.
/// </para>
/// </summary>
internal static class ReentrantCallbackHarness
{
    // No operation here comes near this many callbacks. One that does would never end.
    private const int CallLimit = 10_000;

    [ThreadStatic]
    private static int s_calls;

    [ThreadStatic]
    private static int s_equalsLeft;

    [ThreadStatic]
    private static int s_hashesLeft;

    [ThreadStatic]
    private static Action? s_action;

    /// <summary>
    /// One collection. <paramref name="State"/> describes everything observable about it, and
    /// <paramref name="Grow"/> adds more entries, so that damage to its free slots shows up as well.
    /// </summary>
    internal sealed record Subject(
        Func<string> State,
        Action Grow,
        (string Name, Func<object?> Run)[] Operations,
        (string Name, bool IsChange, Action Run)[] Callbacks);

    /// <summary>Runs every operation with every callback at every point. Returns how many of the calls threw.</summary>
    /// <param name="create">Creates the collection in its starting state.</param>
    /// <param name="equalsOnlyComparesKeys">
    /// Whether an <c>Equals</c> always belongs to a search, so a change made there must throw. A struct key's also tests
    /// a key for the default one, before anything is read.
    /// </param>
    /// <param name="hashesBeforeReading">
    /// Whether every operation hashes before it reads the collection, so a change made by the hasher must not throw.
    /// </param>
    internal static int Run(Func<Subject> create, bool equalsOnlyComparesKeys, bool hashesBeforeReading = false)
    {
        // The call limit cannot stop a loop that makes no calls.
        Task<int> run = Task.Run(() => RunAll(create, equalsOnlyComparesKeys, hashesBeforeReading));
        Check(((IAsyncResult)run).AsyncWaitHandle.WaitOne(TimeSpan.FromMinutes(2)), "The calls do not end.");
        return run.GetAwaiter().GetResult();
    }

    private static int RunAll(Func<Subject> create, bool equalsOnlyComparesKeys, bool hashesBeforeReading)
    {
        int threw = 0;
        Subject names = create();
        for (int o = 0; o < names.Operations.Length; o++)
        {
            for (int c = 0; c < names.Callbacks.Length; c++)
            {
                foreach (bool onEquals in new[] { true, false })
                {
                    for (int n = 1; ; n++)
                    {
                        Subject subject = create();
                        Subject twin = create();
                        (string callback, bool isChange, Action change) = subject.Callbacks[c];
                        string where = $"{names.Operations[o].Name}, {callback} in {(onEquals ? "Equals" : "hash")} {n}";

                        (s_calls, s_equalsLeft, s_hashesLeft, s_action) = (0, onEquals ? n : 0, onEquals ? 0 : n, change);
                        object? result = Outcome(subject.Operations[o].Run);
                        bool ran = s_action is null;
                        (s_equalsLeft, s_hashesLeft, s_action) = (0, 0, null);
                        if (!ran)
                            break;

                        bool stopped = result is InvalidOperationException;
                        if (stopped)
                            threw++;

                        if (!isChange)
                            Check(!stopped, $"{where}: threw, although nothing had changed.");
                        else if (onEquals && equalsOnlyComparesKeys)
                            Check(stopped, $"{where}: did not throw.");
                        else if (!onEquals && hashesBeforeReading)
                            Check(!stopped, $"{where}: threw, although nothing had been read yet.");

                        twin.Callbacks[c].Run();
                        if (!stopped)
                            Same(Describe(Outcome(twin.Operations[o].Run)), Describe(result), where + ": result");

                        Same(twin.State(), subject.State(), where + ": contents");
                        twin.Grow();
                        subject.Grow();
                        Same(twin.State(), subject.State(), where + ": contents after more adds");
                    }
                }
            }
        }

        return threw;
    }

    private static object? Outcome(Func<object?> run)
    {
        try
        {
            return run();
        }
        catch (Exception e) when (e is not TimeoutException)
        {
            return e;
        }
    }

    private static string Describe(object? result) => result is Exception e ? e.GetType().Name : $"{result}";

    private static void Same(string expected, string actual, string where) =>
        Check(expected == actual, $"{where}\nexpected {expected}\nactual   {actual}");

    private static void Check(bool condition, string message)
    {
        if (!condition)
            throw new XunitException(message);
    }

    private static void Tick(ref int left)
    {
        if (++s_calls > CallLimit && s_action is null && s_equalsLeft + s_hashesLeft == 0)
        {
            s_calls = 0;
            throw new TimeoutException("The call does not end.");
        }

        if (left > 0 && --left == 0)
        {
            Action action = s_action!;
            s_action = null;
            s_calls = 0;
            action();
        }
    }

    internal interface IKey<TSelf>
    {
        int Id { get; }

        static abstract TSelf Create(int id);
    }

    internal sealed class ClassKey(int id) : IKey<ClassKey>, IEquatable<ClassKey>
    {
        public int Id => id;

        public static ClassKey Create(int id) => new(id);

        public bool Equals(ClassKey? other)
        {
            Tick(ref s_equalsLeft);
            return other is not null && other.Id == id;
        }

        public override bool Equals(object? obj) => Equals(obj as ClassKey);

        public override int GetHashCode() => id;

        public override string ToString() => $"{id}";
    }

    internal readonly struct StructKey(int id) : IKey<StructKey>, IEquatable<StructKey>
    {
        public int Id => id;

        public static StructKey Create(int id) => new(id);

        public bool Equals(StructKey other)
        {
            Tick(ref s_equalsLeft);
            return other.Id == Id;
        }

        public override bool Equals(object? obj) => obj is StructKey other && Equals(other);

        public override int GetHashCode() => id;

        public override string ToString() => $"{id}";
    }

    /// <summary>Puts every key in one chain.</summary>
    internal struct OneChainHasher<T> : IHashProvider<T> where T : IKey<T>
    {
        public int Hash(T key)
        {
            Tick(ref s_hashesLeft);
            return 1;
        }
    }

    /// <summary>Spreads the keys, so a table that is resized re-links them.</summary>
    internal struct SpreadHasher<T> : IHashProvider<T> where T : IKey<T>
    {
        public int Hash(T key)
        {
            Tick(ref s_hashesLeft);
            return key.Id * 7;
        }
    }
}
