using System.Collections;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using Celerity.Hashing;

namespace Celerity.Collections;

/// <summary>
/// A fixed-capacity <b>time-to-live (TTL) cache</b>: a map whose entries expire a set time after they
/// were written, and which, when full, drops expired entries first and then the entry closest to
/// expiry. Lookups are <c>O(1)</c>, and writes that all use one time-to-live are <c>O(1)</c> amortized
/// (a write first purges every expired entry, each at most once). Parameterized on a custom
/// <see cref="IHashProvider{T}"/> so key hashing devirtualizes and inlines.
/// </summary>
/// <typeparam name="TKey">The type of the keys.</typeparam>
/// <typeparam name="TValue">The type of the cached values.</typeparam>
/// <typeparam name="THasher">
/// The hasher used to compute key hashes. Must be a value type implementing
/// <see cref="IHashProvider{T}"/> so the JIT can devirtualize and inline it.
/// </typeparam>
/// <remarks>
/// <para>
/// <b>The gap.</b> The BCL has no time-to-live cache, and the other caches in this library
/// (<see cref="LruCache{TKey, TValue, THasher}"/>, <see cref="LfuCache{TKey, TValue, THasher}"/>,
/// <see cref="SieveCache{TKey, TValue, THasher}"/>, <see cref="TinyLfuCache{TKey, TValue, THasher}"/>)
/// evict by use, never by age. The usual single-threaded hand-roll pairs a <c>Dictionary</c> of
/// value-and-expiry with a <see cref="PriorityQueue{TElement, TPriority}"/> of expiries. That queue cannot
/// change a priority, so every overwrite pushes a duplicate and leaves a stale entry to skip later: the
/// queue grows with the writes made within one time-to-live, not with the number of keys.
/// </para>
/// <para>
/// <b>Layout.</b> Entries live in a fixed array of <see cref="Capacity"/> slots, found through the
/// key index the other caches share. Expiry order is kept in two structures threaded through those
/// slots. A write whose expiry is no earlier than the latest one so far is appended to a list that is
/// therefore already sorted, in <c>O(1)</c>; with one time-to-live and a clock that does not run
/// backwards, that is every write, and the cache behaves like a first-in, first-out queue. A write that
/// expires sooner than an earlier one (a shorter per-write time-to-live) goes into a min-heap instead, in
/// <c>O(log h)</c> for <c>h</c> such entries. Each slot knows where it sits, so an overwrite moves its
/// entry in place and nothing goes stale. Everything is allocated at construction; no operation
/// allocates afterwards.
/// </para>
/// <para>
/// <b>Expiry.</b> Each entry expires at the time it was written plus its time-to-live: the
/// <see cref="DefaultTimeToLive"/>, or the one passed to that write. Overwriting a key starts its
/// time-to-live again; reading it does not (absolute, not sliding, expiration). An entry is live while
/// the clock reads strictly before its expiry time. <see cref="Timeout.InfiniteTimeSpan"/> means the
/// entry never expires, and a time-to-live too long for the clock to represent is treated the same way.
/// </para>
/// <para>
/// <b>Reads are pure; writes purge.</b> The indexer getter, <see cref="TryGet(TKey, out TValue)"/>,
/// <see cref="ContainsKey(TKey)"/> and <see cref="TryGetTimeToLive(TKey, out TimeSpan)"/> treat an
/// expired entry as absent but change nothing, so they never invalidate an enumerator. Every write
/// (<see cref="AddOrUpdate(TKey, TValue)"/>, <see cref="TryAdd(TKey, TValue)"/>,
/// <see cref="Add(TKey, TValue)"/>, <see cref="Remove(TKey)"/>) first removes every entry that has
/// expired, as does <see cref="RemoveExpired"/>. An expired entry therefore stays resident, and keeps
/// its value reachable, until the next write or <see cref="RemoveExpired"/>; <see cref="Count"/> includes it until then.
/// </para>
/// <para>
/// <b>Eviction.</b> Inserting a new key into a cache that is still full after the purge evicts the
/// entry with the earliest expiry time. That is Redis's <c>volatile-ttl</c> policy, except that entries
/// that never expire are not exempt: once they are all that is left, they are evicted too. When every
/// write uses the same time-to-live this is first-in, first-out by last write. Entries whose expiry
/// times are equal are evicted in no particular order.
/// </para>
/// <para>
/// <b>Time.</b> The clock is a <see cref="System.TimeProvider"/>, <see cref="TimeProvider.System"/> by
/// default, which the cache reads through <see cref="Stopwatch.GetTimestamp"/> without a virtual call.
/// Pass your own provider to drive expiry from a test clock. The clock must not run backwards, and
/// is assumed never to read <see cref="long.MaxValue"/>.
/// </para>
/// <para>This type is not thread-safe; concurrent callers must synchronize externally.</para>
/// </remarks>
public class TtlCache<TKey, TValue, THasher>
    : IEnumerable<KeyValuePair<TKey, TValue?>>
    where THasher : struct, IHashProvider<TKey>
{
    // The expiry time of an entry that never expires.
    private const long Never = long.MaxValue;

    // Key -> slot index, chained through the slots themselves. A slot never moves while its entry is
    // resident, so heap reordering never touches the index.
    // Not readonly: the index counts its own changes.
    private CacheKeyIndex<TKey, THasher> _index;

    // Sentinels: "no slot" in a link, and the HeapPosition of a slot in the list or free.
    private const int Nil = -1;
    private const int InList = -1;
    private const int FreeSlot = -2;

    // Per slot: the value, the expiry time, and where the slot sits in expiry order (see "expiry order"
    // below). Free slots form a stack through Next.
    private readonly Entry[] _entries;

    // The min-heap of slots whose expiry came out of write order; positions [0, _heapCount) are used.
    private readonly HeapNode[] _heap;
    private int _heapCount;

    private int _head;      // the list's earliest-expiring slot, or Nil
    private int _tail;      // the list's latest-expiring slot, or Nil
    private int _freeHead;  // top of the free-slot stack, or Nil when full

    // null reads Stopwatch.GetTimestamp directly, which is what TimeProvider.System does, minus the
    // virtual call.
    private readonly TimeProvider? _clock;
    private readonly long _frequency;
    private readonly long _defaultTicks;
    private readonly TimeSpan _defaultTimeToLive;

    private readonly int _capacity;
    private int _count;

    // Incremented on every insert, eviction, removal and non-empty clear, so active enumerators can
    // detect structural modification. Overwriting a value or its expiry does not move a slot and is not
    // structural.
    private int _version;

    /// <summary>
    /// Initializes a new empty cache that holds at most <paramref name="capacity"/> entries, each
    /// expiring <paramref name="defaultTimeToLive"/> after it is written unless the write names its own
    /// time-to-live, timed by <see cref="TimeProvider.System"/>.
    /// </summary>
    /// <param name="capacity">The maximum number of entries the cache retains. Must be at least 1.</param>
    /// <param name="defaultTimeToLive">
    /// How long an entry stays live after it is written. Must be positive, or
    /// <see cref="Timeout.InfiniteTimeSpan"/> for entries that never expire.
    /// </param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="capacity"/> is less than 1, or <paramref name="defaultTimeToLive"/> is neither
    /// positive nor <see cref="Timeout.InfiniteTimeSpan"/>.
    /// </exception>
    public TtlCache(int capacity, TimeSpan defaultTimeToLive)
        : this(capacity, defaultTimeToLive, TimeProvider.System)
    {
    }

    /// <summary>
    /// Initializes a new empty cache that holds at most <paramref name="capacity"/> entries, each
    /// expiring <paramref name="defaultTimeToLive"/> after it is written unless the write names its own
    /// time-to-live, timed by <paramref name="timeProvider"/>.
    /// </summary>
    /// <param name="capacity">The maximum number of entries the cache retains. Must be at least 1.</param>
    /// <param name="defaultTimeToLive">
    /// How long an entry stays live after it is written. Must be positive, or
    /// <see cref="Timeout.InfiniteTimeSpan"/> for entries that never expire.
    /// </param>
    /// <param name="timeProvider">
    /// The clock, read through <see cref="TimeProvider.GetTimestamp"/>. Its
    /// <see cref="TimeProvider.TimestampFrequency"/> is read once, here.
    /// </param>
    /// <exception cref="ArgumentNullException"><paramref name="timeProvider"/> is <c>null</c>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="capacity"/> is less than 1, <paramref name="defaultTimeToLive"/> is neither
    /// positive nor <see cref="Timeout.InfiniteTimeSpan"/>, or the provider's timestamp frequency is not positive.
    /// </exception>
    public TtlCache(int capacity, TimeSpan defaultTimeToLive, TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        if (capacity < 1)
            throw new ArgumentOutOfRangeException(nameof(capacity), capacity, "Capacity must be at least 1.");

        long frequency = timeProvider.TimestampFrequency;
        if (frequency <= 0)
            throw new ArgumentOutOfRangeException(nameof(timeProvider), frequency, "The timestamp frequency must be positive.");

        _clock = ReferenceEquals(timeProvider, TimeProvider.System) ? null : timeProvider;
        _frequency = frequency;
        _defaultTicks = ToTicks(defaultTimeToLive, nameof(defaultTimeToLive));
        _defaultTimeToLive = defaultTimeToLive;

        _capacity = capacity;
        _index = new CacheKeyIndex<TKey, THasher>(capacity);
        _entries = new Entry[capacity];
        _heap = new HeapNode[capacity];
        InitSlots();
    }

    /// <summary>
    /// Gets the maximum number of entries the cache retains.
    /// </summary>
    public int Capacity => _capacity;

    /// <summary>
    /// Gets the number of resident entries (never greater than <see cref="Capacity"/>). This includes
    /// entries that have expired since the last write; call <see cref="RemoveExpired"/> first for a
    /// count of live entries only.
    /// </summary>
    public int Count => _count;

    /// <summary>
    /// Gets the time-to-live a write uses when it does not name its own.
    /// </summary>
    public TimeSpan DefaultTimeToLive => _defaultTimeToLive;

    /// <summary>
    /// Gets the clock the cache reads.
    /// </summary>
    public TimeProvider TimeProvider => _clock ?? TimeProvider.System;

    /// <summary>
    /// Gets or sets the value associated with the specified key.
    /// </summary>
    /// <param name="key">The key of the value to get or set.</param>
    /// <returns>The value associated with <paramref name="key"/>.</returns>
    /// <remarks>
    /// The getter changes nothing and throws <see cref="KeyNotFoundException"/> if the key is absent
    /// or expired. The setter is <see cref="AddOrUpdate(TKey, TValue)"/>: it writes the value with the
    /// <see cref="DefaultTimeToLive"/>.
    /// </remarks>
    /// <exception cref="KeyNotFoundException">The key is absent or expired (getter only).</exception>
    public TValue? this[TKey key]
    {
        get
        {
            if (!TryGet(key, out TValue? value))
                throw new KeyNotFoundException($"Key {key} not found.");
            return value;
        }
        set => AddOrUpdate(key, value);
    }

    /// <summary>
    /// Attempts to get the value associated with <paramref name="key"/>. An expired entry reads as
    /// absent. Nothing is changed, so active enumerators stay valid.
    /// </summary>
    /// <param name="key">The key to look up.</param>
    /// <param name="value">
    /// When this method returns, contains the cached value if the key was found and live; otherwise the
    /// default value of <typeparamref name="TValue"/>.
    /// </param>
    /// <returns><c>true</c> if the key was found and has not expired; otherwise <c>false</c>.</returns>
    public bool TryGet(TKey key, out TValue? value)
    {
        int slot = _index.Find(key);
        if (slot >= 0)
        {
            // Read the whole entry before the clock, which may be the caller's and may change the cache. Not
            // into `value` yet: the clock can reach the caller's variable too.
            ref Entry entry = ref _entries[slot];
            long expiry = entry.Expiry;
            TValue? found = entry.Value;
            if (Now() < expiry)
            {
                value = found;
                return true;
            }
        }
        value = default;
        return false;
    }

    /// <summary>
    /// Determines whether <paramref name="key"/> is present and has not expired. Nothing is changed.
    /// </summary>
    /// <param name="key">The key to locate.</param>
    /// <returns><c>true</c> if the key is found and live; otherwise <c>false</c>.</returns>
    public bool ContainsKey(TKey key)
    {
        int slot = _index.Find(key);
        return slot >= 0 && _entries[slot].Expiry > Now();
    }

    /// <summary>
    /// Attempts to get how long the entry for <paramref name="key"/> has left before it expires.
    /// Nothing is changed.
    /// </summary>
    /// <param name="key">The key to look up.</param>
    /// <param name="timeToLive">
    /// When this method returns, the time left, rounded up to a whole <see cref="TimeSpan"/> tick, or
    /// <see cref="Timeout.InfiniteTimeSpan"/> for an entry that never expires, if the key was found
    /// and live; otherwise <see cref="TimeSpan.Zero"/>.
    /// </param>
    /// <returns><c>true</c> if the key was found and has not expired; otherwise <c>false</c>.</returns>
    public bool TryGetTimeToLive(TKey key, out TimeSpan timeToLive)
    {
        int slot = _index.Find(key);
        if (slot >= 0)
        {
            long expiry = _entries[slot].Expiry;
            long now = Now();
            if (now < expiry)
            {
                timeToLive = expiry == Never ? Timeout.InfiniteTimeSpan : ToTimeSpan(expiry - now);
                return true;
            }
        }
        timeToLive = TimeSpan.Zero;
        return false;
    }

    /// <summary>
    /// Writes <paramref name="value"/> under <paramref name="key"/> with the
    /// <see cref="DefaultTimeToLive"/>, adding the key or overwriting it and restarting its
    /// time-to-live. Expired entries are removed first; then, if the key is new and the cache is
    /// full, the entry with the earliest expiry time is evicted.
    /// </summary>
    /// <param name="key">The key to add or update.</param>
    /// <param name="value">The value to associate with <paramref name="key"/>.</param>
    public void AddOrUpdate(TKey key, TValue? value) => Write(key, value, _defaultTicks, overwrite: true);

    /// <summary>
    /// Writes <paramref name="value"/> under <paramref name="key"/> with its own
    /// <paramref name="timeToLive"/>, adding the key or overwriting it and restarting its
    /// time-to-live. Expired entries are removed first; then, if the key is new and the cache is
    /// full, the entry with the earliest expiry time is evicted.
    /// </summary>
    /// <param name="key">The key to add or update.</param>
    /// <param name="value">The value to associate with <paramref name="key"/>.</param>
    /// <param name="timeToLive">
    /// How long the entry stays live. Must be positive, or <see cref="Timeout.InfiniteTimeSpan"/>.
    /// </param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="timeToLive"/> is neither positive nor <see cref="Timeout.InfiniteTimeSpan"/>.
    /// </exception>
    public void AddOrUpdate(TKey key, TValue? value, TimeSpan timeToLive)
        => Write(key, value, ToTicks(timeToLive, nameof(timeToLive)), overwrite: true);

    /// <summary>
    /// Attempts to add <paramref name="key"/> with <paramref name="value"/> and the
    /// <see cref="DefaultTimeToLive"/>. Expired entries are removed first, so an expired key counts as
    /// absent; then, if the cache is full, the entry with the earliest expiry time is evicted.
    /// </summary>
    /// <param name="key">The key of the element to add.</param>
    /// <param name="value">The value of the element to add.</param>
    /// <returns>
    /// <c>true</c> if the entry was added; <c>false</c> if a live entry with the key already exists, in
    /// which case its value and expiry time are left unchanged.
    /// </returns>
    public bool TryAdd(TKey key, TValue? value) => Write(key, value, _defaultTicks, overwrite: false);

    /// <summary>
    /// Attempts to add <paramref name="key"/> with <paramref name="value"/> and its own
    /// <paramref name="timeToLive"/>. Expired entries are removed first, so an expired key counts as
    /// absent; then, if the cache is full, the entry with the earliest expiry time is evicted.
    /// </summary>
    /// <param name="key">The key of the element to add.</param>
    /// <param name="value">The value of the element to add.</param>
    /// <param name="timeToLive">
    /// How long the entry stays live. Must be positive, or <see cref="Timeout.InfiniteTimeSpan"/>.
    /// </param>
    /// <returns>
    /// <c>true</c> if the entry was added; <c>false</c> if a live entry with the key already exists, in
    /// which case its value and expiry time are left unchanged.
    /// </returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="timeToLive"/> is neither positive nor <see cref="Timeout.InfiniteTimeSpan"/>.
    /// </exception>
    public bool TryAdd(TKey key, TValue? value, TimeSpan timeToLive)
        => Write(key, value, ToTicks(timeToLive, nameof(timeToLive)), overwrite: false);

    /// <summary>
    /// Adds <paramref name="key"/> with <paramref name="value"/> and the <see cref="DefaultTimeToLive"/>,
    /// as <see cref="TryAdd(TKey, TValue)"/> does, but throws if a live entry with the key exists.
    /// </summary>
    /// <param name="key">The key of the element to add.</param>
    /// <param name="value">The value of the element to add.</param>
    /// <exception cref="ArgumentException">A live entry with the same <paramref name="key"/> already exists.</exception>
    public void Add(TKey key, TValue? value)
    {
        if (!TryAdd(key, value))
            throw new ArgumentException($"An element with key {key} already exists.", nameof(key));
    }

    /// <summary>
    /// Adds <paramref name="key"/> with <paramref name="value"/> and its own
    /// <paramref name="timeToLive"/>, as <see cref="TryAdd(TKey, TValue, TimeSpan)"/> does, but throws
    /// if a live entry with the key exists.
    /// </summary>
    /// <param name="key">The key of the element to add.</param>
    /// <param name="value">The value of the element to add.</param>
    /// <param name="timeToLive">
    /// How long the entry stays live. Must be positive, or <see cref="Timeout.InfiniteTimeSpan"/>.
    /// </param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="timeToLive"/> is neither positive nor <see cref="Timeout.InfiniteTimeSpan"/>.
    /// </exception>
    /// <exception cref="ArgumentException">A live entry with the same <paramref name="key"/> already exists.</exception>
    public void Add(TKey key, TValue? value, TimeSpan timeToLive)
    {
        if (!TryAdd(key, value, timeToLive))
            throw new ArgumentException($"An element with key {key} already exists.", nameof(key));
    }

    /// <summary>
    /// Removes the entry with the specified key. Expired entries are removed first, so an expired key
    /// counts as absent.
    /// </summary>
    /// <param name="key">The key of the element to remove.</param>
    /// <returns><c>true</c> if a live entry was removed; otherwise <c>false</c>.</returns>
    public bool Remove(TKey key) => Remove(key, out _);

    /// <summary>
    /// Removes the entry with the specified key and returns its value. Expired entries are removed
    /// first, so an expired key counts as absent.
    /// </summary>
    /// <param name="key">The key of the element to remove.</param>
    /// <param name="value">
    /// When this method returns, contains the value that was associated with <paramref name="key"/> if
    /// a live entry was removed; otherwise the default value of <typeparamref name="TValue"/>.
    /// </param>
    /// <returns><c>true</c> if a live entry was removed; otherwise <c>false</c>.</returns>
    public bool Remove(TKey key, out TValue? value)
    {
        PurgeExpired(Now());

        int slot = _index.Find(key);
        if (slot < 0)
        {
            value = default;
            return false;
        }

        value = _entries[slot].Value;
        Detach(slot);
        Free(slot);
        _version++;
        return true;
    }

    /// <summary>
    /// Removes every entry that has expired, releasing its key and value.
    /// </summary>
    /// <returns>The number of entries removed.</returns>
    /// <remarks>
    /// Writes already do this, so a cache that is written regularly needs no call. Call it to release
    /// expired values from a cache that has gone quiet, or before reading <see cref="Count"/>. The cost
    /// is <c>O(1)</c> per entry removed from the in-order list, <c>O(log h)</c> per entry removed from
    /// the heap of <c>h</c> out-of-order entries, and <c>O(1)</c> when nothing has expired.
    /// </remarks>
    public int RemoveExpired() => PurgeExpired(Now());

    /// <summary>
    /// Removes all entries from the cache. The backing storage (sized to <see cref="Capacity"/>) is retained.
    /// Clearing a non-empty cache resets every slot, so it costs <c>O(</c><see cref="Capacity"/><c>)</c>
    /// however few entries it holds.
    /// </summary>
    public void Clear()
    {
        if (_count == 0)
            return;

        _index.Clear();
        InitSlots();
        _count = 0;
        _version++;
    }

    /// <summary>
    /// Returns an allocation-free struct enumerator over the entries that are live when it is created,
    /// in no particular order. Enumeration changes nothing and visits every slot, so it costs
    /// <c>O(</c><see cref="Capacity"/><c>)</c>. <see cref="Enumerator.MoveNext"/> throws
    /// <see cref="InvalidOperationException"/> when an entry was inserted, evicted or removed since the
    /// enumerator was taken, including by the purge a write runs first; overwriting a live entry does not.
    /// </summary>
    /// <returns>A struct enumerator over this cache.</returns>
    public Enumerator GetEnumerator() => new Enumerator(this);

    IEnumerator<KeyValuePair<TKey, TValue?>> IEnumerable<KeyValuePair<TKey, TValue?>>.GetEnumerator()
        => GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    // ---- time -----------------------------------------------------------------------------------

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private long Now() => _clock is null ? Stopwatch.GetTimestamp() : _clock.GetTimestamp();

    // Converts a time-to-live to clock ticks, rounded up so a positive time-to-live is at least one
    // tick. Infinite, and anything too long for a long, is Never.
    private long ToTicks(TimeSpan timeToLive, string paramName)
    {
        if (timeToLive == Timeout.InfiniteTimeSpan)
            return Never;
        if (timeToLive <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(paramName, timeToLive, "The time-to-live must be positive, or Timeout.InfiniteTimeSpan.");

        Int128 scaled = (Int128)timeToLive.Ticks * _frequency;
        Int128 ticks = (scaled + (TimeSpan.TicksPerSecond - 1)) / TimeSpan.TicksPerSecond;
        return ticks >= Never ? Never : (long)ticks;
    }

    // Converts a positive clock-tick count to a TimeSpan, rounded up, saturating at TimeSpan.MaxValue.
    private TimeSpan ToTimeSpan(long ticks)
    {
        Int128 scaled = (Int128)ticks * TimeSpan.TicksPerSecond;
        Int128 spanTicks = (scaled + (_frequency - 1)) / _frequency;
        return spanTicks >= TimeSpan.MaxValue.Ticks ? TimeSpan.MaxValue : new TimeSpan((long)spanTicks);
    }

    // now + ticks, saturating at Never. ticks is positive, so the sum wraps only when it overflows.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static long ExpiryFrom(long now, long ticks)
    {
        if (ticks == Never)
            return Never;
        long expiry = unchecked(now + ticks);
        return expiry < now ? Never : expiry;
    }

    // ---- writes ---------------------------------------------------------------------------------

    private bool Write(TKey key, TValue? value, long ticks, bool overwrite)
    {
        long now = Now();
        PurgeExpired(now);
        long expiry = ExpiryFrom(now, ticks);

        int hash = CacheKeyIndex<TKey, THasher>.HashOf(key);
        int slot = _index.Find(key, hash);
        if (slot >= 0)
        {
            if (!overwrite)
                return false;

            // Not structural: the slot keeps its place; only its position in expiry order moves.
            _entries[slot].Value = value;
            Detach(slot);
            Attach(slot, expiry);
            return true;
        }

        if (_count == _capacity)
        {
            // Evict the entry closest to expiry and reuse its slot.
            slot = Earliest();
            Detach(slot);
            _index.Remove(slot);
        }
        else
        {
            slot = _freeHead;
            _freeHead = _entries[slot].Next;
            _count++;
        }

        _index.Insert(slot, key, hash);
        _entries[slot].Value = value;
        Attach(slot, expiry);
        _version++;
        return true;
    }

    // Removes every entry whose expiry time is at or before now.
    private int PurgeExpired(long now)
    {
        int removed = 0;
        while (true)
        {
            int slot = Earliest();
            if (slot == Nil || _entries[slot].Expiry > now)
                break;
            Detach(slot);
            Free(slot);
            removed++;
        }
        if (removed > 0)
            _version++;
        return removed;
    }

    // ---- expiry order ---------------------------------------------------------------------------
    //
    // Resident slots are ordered by expiry in two structures. The list holds slots in nondecreasing
    // expiry order, earliest at the head; a write whose expiry is no earlier than the tail's is appended
    // there in O(1). With one time-to-live and a clock that does not run backwards that is every write,
    // so the heap stays empty. A write that would expire before the tail (a shorter time-to-live than an
    // earlier write's) goes into the min-heap instead. The entry closest to expiry is whichever of the
    // list head and the heap root expires first.

    // The resident slot closest to expiry, or Nil when the cache is empty.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int Earliest()
    {
        int slot = _head;
        if (_heapCount > 0)
        {
            HeapNode root = _heap[0];
            if (slot == Nil || root.Expiry < _entries[slot].Expiry)
                slot = root.Slot;
        }
        return slot;
    }

    // Records expiry for a resident slot that is in neither structure.
    private void Attach(int slot, long expiry)
    {
        ref Entry entry = ref _entries[slot];
        entry.Expiry = expiry;
        int tail = _tail;
        if (tail == Nil || expiry >= _entries[tail].Expiry)
        {
            entry.HeapPosition = InList;
            entry.Prev = tail;
            entry.Next = Nil;
            if (tail == Nil)
                _head = slot;
            else
                _entries[tail].Next = slot;
            _tail = slot;
        }
        else
        {
            SiftUp(_heapCount++, new HeapNode(expiry, slot));
        }
    }

    // Takes a resident slot out of whichever structure holds it.
    private void Detach(int slot)
    {
        ref Entry entry = ref _entries[slot];
        int position = entry.HeapPosition;
        if (position >= 0)
        {
            int last = --_heapCount;
            if (position != last)
            {
                // The node moved from the last leaf may belong above or below the hole.
                HeapNode moved = _heap[last];
                if (position > 0 && moved.Expiry < _heap[(position - 1) >> 1].Expiry)
                    SiftUp(position, moved);
                else
                    SiftDown(position, moved);
            }
            return;
        }

        int prev = entry.Prev;
        int next = entry.Next;
        if (prev == Nil) _head = next; else _entries[prev].Next = next;
        if (next == Nil) _tail = prev; else _entries[next].Prev = prev;
    }

    // Releases a detached resident slot's key and value and pushes it onto the free stack.
    private void Free(int slot)
    {
        _index.Remove(slot);
        ref Entry entry = ref _entries[slot];
        entry.Value = default;
        entry.HeapPosition = FreeSlot;
        entry.Next = _freeHead;
        _freeHead = slot;
        _count--;
    }

    // ---- heap -----------------------------------------------------------------------------------

    // Places `node` at `position` or above it, moving later-expiring parents down into the hole.
    private void SiftUp(int position, HeapNode node)
    {
        HeapNode[] heap = _heap;
        Entry[] entries = _entries;
        while (position > 0)
        {
            int parent = (position - 1) >> 1;
            HeapNode up = heap[parent];
            if (up.Expiry <= node.Expiry)
                break;
            heap[position] = up;
            entries[up.Slot].HeapPosition = position;
            position = parent;
        }
        heap[position] = node;
        entries[node.Slot].HeapPosition = position;
    }

    // Places `node` at `position` or below it, moving earlier-expiring children up into the hole.
    private void SiftDown(int position, HeapNode node)
    {
        HeapNode[] heap = _heap;
        Entry[] entries = _entries;
        int count = _heapCount;
        while (true)
        {
            // Past 2^30 the doubling wraps negative, and the unsigned compare stops there, which is
            // right: such a child index would exceed any count an array can hold.
            int child = (position << 1) + 1;
            if ((uint)child >= (uint)count)
                break;
            int right = child + 1;
            if (right < count && heap[right].Expiry < heap[child].Expiry)
                child = right;
            HeapNode down = heap[child];
            if (down.Expiry >= node.Expiry)
                break;
            heap[position] = down;
            entries[down.Slot].HeapPosition = position;
            position = child;
        }
        heap[position] = node;
        entries[node.Slot].HeapPosition = position;
    }

    // Every slot free and on the free stack, both structures empty.
    private void InitSlots()
    {
        Entry[] entries = _entries;
        for (int i = 0; i < entries.Length; i++)
            entries[i] = new Entry { HeapPosition = FreeSlot, Next = i + 1 < entries.Length ? i + 1 : Nil };
        _freeHead = 0;
        _head = Nil;
        _tail = Nil;
        _heapCount = 0;
    }

    private struct Entry
    {
        public TValue? Value;
        public long Expiry;

        // A heap position (>= 0), InList, or FreeSlot.
        public int HeapPosition;

        // List neighbours while InList; Next is the free-stack link while FreeSlot.
        public int Prev;
        public int Next;
    }

    private readonly struct HeapNode
    {
        public readonly long Expiry;
        public readonly int Slot;

        public HeapNode(long expiry, int slot)
        {
            Expiry = expiry;
            Slot = slot;
        }
    }

    /// <summary>
    /// A struct enumerator over a <see cref="TtlCache{TKey, TValue, THasher}"/> that yields the entries
    /// that were live when it was created, in slot order. Because it is a struct, iterating it via
    /// <c>foreach</c> avoids the allocation a compiler-generated <c>IEnumerator&lt;T&gt;</c> would incur.
    /// </summary>
    public struct Enumerator : IEnumerator<KeyValuePair<TKey, TValue?>>
    {
        private readonly TtlCache<TKey, TValue, THasher> _cache;
        private readonly int _version;
        private readonly long _now;
        private int _slot;
        private KeyValuePair<TKey, TValue?> _current;

        internal Enumerator(TtlCache<TKey, TValue, THasher> cache)
        {
            _cache = cache;
            _version = cache._version;
            _now = cache.Now();
            _slot = -1;
            _current = default;
        }

        /// <summary>Gets the entry at the current position of the enumerator.</summary>
        public readonly KeyValuePair<TKey, TValue?> Current => _current;

        readonly object IEnumerator.Current => _current;

        /// <summary>
        /// Advances the enumerator to the next live entry.
        /// </summary>
        /// <returns><c>true</c> if the enumerator advanced to a new entry; otherwise <c>false</c>.</returns>
        /// <exception cref="InvalidOperationException">An entry was inserted, evicted or removed since the enumerator was created.</exception>
        public bool MoveNext()
        {
            TtlCache<TKey, TValue, THasher> cache = _cache;
            if (_version != cache._version)
                ThrowModified();

            Entry[] entries = cache._entries;
            while (++_slot < entries.Length)
            {
                ref Entry entry = ref entries[_slot];
                if (entry.HeapPosition != FreeSlot && _now < entry.Expiry)
                {
                    _current = new KeyValuePair<TKey, TValue?>(cache._index.Keys[_slot], entry.Value);
                    return true;
                }
            }

            // Park past the end so later calls stay exhausted.
            _slot = entries.Length - 1;
            _current = default;
            return false;
        }

        /// <summary>Resets the enumerator to its initial position, before the first entry.</summary>
        /// <exception cref="InvalidOperationException">An entry was inserted, evicted or removed since the enumerator was created.</exception>
        public void Reset()
        {
            if (_version != _cache._version)
                ThrowModified();

            _slot = -1;
            _current = default;
        }

        /// <summary>Releases any resources held by the enumerator. No-op for this type.</summary>
        public readonly void Dispose() { }

        private static void ThrowModified()
            => throw new InvalidOperationException("Collection was modified; enumeration operation may not execute.");
    }
}
