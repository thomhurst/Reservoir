#nullable enable

using System;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;

namespace Reservoir;

/// <summary>Dense bounded storage for large pools, striped to spread atomic contention.</summary>
[DebuggerNonUserCode]
internal sealed class StripedObjectStore<T>
    where T : class
{
    private const int MaximumStripeCount = 32;
    private const int MinimumSlotsPerStripe = 8;

    [ThreadStatic]
    private static int s_threadStripe;

    // One-based index of the last successful remote stripe. Only cache affinity, never items or
    // store references; another store of the same T can reuse this hint with a different size.
    [ThreadStatic]
    private static int s_lastRentStripe;

    private static int s_nextThreadStripe;

    private readonly Stripe[] _stripes;
    private readonly int _stripeMask;
    private readonly ulong _stripeModulusMultiplier;

    internal StripedObjectStore(int capacity)
        : this(capacity, Environment.ProcessorCount)
    {
    }

    internal StripedObjectStore(int capacity, int processorLimit)
    {
        int stripeCount = GetStripeCount(capacity, processorLimit);
        _stripeMask = (stripeCount & (stripeCount - 1)) == 0 ? stripeCount - 1 : -1;
        _stripeModulusMultiplier = ulong.MaxValue / (uint)stripeCount + 1;
        _stripes = new Stripe[stripeCount];

        int baseCapacity = capacity / stripeCount;
        int extraSlots = capacity % stripeCount;

        for (int i = 0; i < stripeCount; i++)
        {
            _stripes[i] = new PaddedStripe(baseCapacity + (i < extraSlots ? 1 : 0));
        }
    }

    /// <summary>Takes a retained item, or returns <see langword="null"/> when the store is empty.</summary>
    /// <remarks>
    /// Returning the item instead of a <see langword="bool"/> with an <see langword="out"/>
    /// parameter keeps it in a register: an <see langword="out"/> reference is an address-exposed
    /// stack slot that callers zero and every store into it pays a checked write barrier.
    /// </remarks>
    internal T? TryPop()
    {
        int start = GetStartStripe();
        return TryPopAt(_stripes, start) ?? TryPopSlow(start);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private T? TryPopSlow(int start)
    {
        Stripe[] stripes = _stripes;

        // A completion thread often returns to the same remote stripe repeatedly. Try that
        // location before scanning, while keeping same-thread reuse on the home stripe.
        int hint = s_lastRentStripe - 1;
        if ((uint)hint < (uint)stripes.Length && hint != start && TryPopAt(stripes, hint) is { } hinted)
        {
            return hinted;
        }

        int index = start;
        for (int i = 1; i < stripes.Length; i++)
        {
            if (++index == stripes.Length)
            {
                index = 0;
            }

            if (TryPopAt(stripes, index) is { } item)
            {
                s_lastRentStripe = index + 1;
                return item;
            }
        }

        return null;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static T? TryPopAt(Stripe[] stripes, int index)
    {
        Stripe stripe = stripes[index];
        T? observed = Volatile.Read(ref stripe.FastItem);
        if (observed is not null
            && ReferenceEquals(Interlocked.CompareExchange(ref stripe.FastItem, null, observed), observed))
        {
            return observed;
        }

        return TryPop(stripe);
    }

    internal bool TryPush(T item)
    {
        int start = GetStartStripe();
        return TryPushAt(_stripes[start], item) || TryPushSlow(start, item);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private bool TryPushSlow(int start, T item)
    {
        Stripe[] stripes = _stripes;
        int index = start;
        for (int i = 1; i < stripes.Length; i++)
        {
            if (++index == stripes.Length)
            {
                index = 0;
            }

            if (TryPushAt(stripes[index], item))
            {
                return true;
            }
        }

        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryPushAt(Stripe stripe, T item)
    {
        // Test before the exchange so an occupied direct slot costs a shared read instead of
        // a failed locked operation that steals the line from the stripe's other users.
        return (Volatile.Read(ref stripe.FastItem) is null
                && Interlocked.CompareExchange(ref stripe.FastItem, item, null) is null)
            || TryPush(stripe, item);
    }

    // Each stripe is a bounded MPMC ring (Vyukov): a per-cell sequence number tells a claimant
    // whether the cell is ready, so a pop or push owns its cell after a single head or tail CAS.
    //
    // Poppers own the head line and pushers own the tail line. Each end keeps a cached copy of
    // the opposite index on its own line, so it reads the other end's line only when the cached
    // copy says the ring may be empty (for a pop) or full (for a push). Every cached value is an
    // earlier read of an index that never decreases, so it can only understate the items
    // available to a pop or the room available to a push: a stale copy costs a refresh, never an
    // extra item. 32-bit runtimes can tear a 64-bit field, so they read the opposite index.
    private static T? TryPop(Stripe stripe)
    {
        long position = Volatile.Read(ref stripe.Head);
        if (IntPtr.Size == 8)
        {
            if (position - Volatile.Read(ref stripe.CachedTail) >= 0)
            {
                // An empty stripe answers from its index lines alone, without touching a cell.
                long tail = Volatile.Read(ref stripe.Tail);
                if (tail == position)
                {
                    return null;
                }

                Volatile.Write(ref stripe.CachedTail, tail);
            }
        }
        else if (Volatile.Read(ref stripe.Tail) == position)
        {
            return null;
        }

        return TryPopNonEmpty(stripe, position);
    }

    private static T? TryPopNonEmpty(Stripe stripe, long position)
    {
        Cell[] cells = stripe.Cells;
        int mask = stripe.Mask;
        SpinWait spinner = default;
        while (true)
        {
            ref Cell cell = ref GetCell(cells, (int)position & mask);
            long difference = Volatile.Read(ref cell.Sequence) - (position + 1);
            if (difference == 0)
            {
                long observed = Interlocked.CompareExchange(ref stripe.Head, position + 1, position);
                if (observed == position)
                {
                    // Winning the head CAS owns this cell until its sequence is republished.
                    T? item = cell.Item;
                    cell.Item = null;
                    Volatile.Write(ref cell.Sequence, position + mask + 1);
                    return item;
                }

                position = observed;
            }
            else if (difference < 0)
            {
                if (Volatile.Read(ref stripe.Tail) == position)
                {
                    return null;
                }

                // A pusher claimed this cell and is publishing it: the stripe is not empty.
                spinner.SpinOnce();
                position = Volatile.Read(ref stripe.Head);
            }
            else
            {
                position = Volatile.Read(ref stripe.Head);
            }
        }
    }

    private static bool TryPush(Stripe stripe, T item)
    {
        Cell[] cells = stripe.Cells;
        int mask = stripe.Mask;
        int capacity = stripe.Capacity;
        long position = Volatile.Read(ref stripe.Tail);
        SpinWait spinner = default;
        while (true)
        {
            // The ring rounds up to a power of two; a head read after the tail can only
            // overstate occupancy, so the exact capacity is never exceeded.
            if (IntPtr.Size == 8)
            {
                if (position - Volatile.Read(ref stripe.CachedHead) >= capacity)
                {
                    long head = Volatile.Read(ref stripe.Head);
                    if (position - head >= capacity)
                    {
                        return false;
                    }

                    Volatile.Write(ref stripe.CachedHead, head);
                }
            }
            else if (position - Volatile.Read(ref stripe.Head) >= capacity)
            {
                return false;
            }

            ref Cell cell = ref GetCell(cells, (int)position & mask);
            long difference = Volatile.Read(ref cell.Sequence) - position;
            if (difference == 0)
            {
                long observed = Interlocked.CompareExchange(ref stripe.Tail, position + 1, position);
                if (observed == position)
                {
                    cell.Item = item;
                    Volatile.Write(ref cell.Sequence, position + 1);
                    return true;
                }

                position = observed;
            }
            else if (difference < 0)
            {
                // The capacity check found room, so a popper claimed this cell and is releasing
                // it. Wait rather than reject an item the pool has room for.
                spinner.SpinOnce();
                position = Volatile.Read(ref stripe.Tail);
            }
            else
            {
                position = Volatile.Read(ref stripe.Tail);
            }
        }
    }

    // The index is already masked to the ring length, so the bounds check is redundant and
    // skipping it keeps the array length (on the header line) out of the loop.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ref Cell GetCell(Cell[] cells, int index)
    {
#if NET5_0_OR_GREATER
        return ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(cells), index);
#else
        return ref cells[index];
#endif
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int GetStartStripe()
    {
        int threadStripe = s_threadStripe;
        if (threadStripe == 0)
        {
            threadStripe = AssignThreadStripe();
        }

        return GetAffinityIndex(unchecked((uint)(threadStripe - 1)));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int AssignThreadStripe()
    {
        int threadStripe;
        do
        {
            threadStripe = Interlocked.Increment(ref s_nextThreadStripe);
        }
        while (threadStripe == 0);

        s_threadStripe = threadStripe;
        return threadStripe;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal int GetAffinityIndex(uint threadOrdinal)
    {
        if (_stripeMask >= 0)
        {
            return (int)(threadOrdinal & (uint)_stripeMask);
        }

        uint stripeCount = (uint)_stripes.Length;
        if (IntPtr.Size == 8)
        {
            return (int)FastMod(threadOrdinal, stripeCount, _stripeModulusMultiplier);
        }

        return (int)(threadOrdinal % stripeCount);
    }

    internal static int GetStripeCount(int capacity, int processorLimit)
    {
        int capacityLimit = Math.Max(1, capacity / MinimumSlotsPerStripe);
        int processorCount = Math.Min(processorLimit, MaximumStripeCount);
        return Math.Max(1, Math.Min(processorCount, capacityLimit));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint FastMod(uint value, uint divisor, ulong multiplier)
    {
        return (uint)(((((multiplier * value) >> 32) + 1) * divisor) >> 32);
    }

    // A stripe is the unit of contention. The base-class leading pad and the allocated subclass's
    // trailing pad keep neighbouring objects off its lines (see CacheLinePadded), and each level
    // below ends with a full cache-line pad so that no two groups share a line: the read-only
    // ring description, the direct slot, the consumer (head) end, and the producer (tail) end.
    // Every level is a separate class because auto layout places a class's references before its
    // value-type fields, so a pad declared in the same class could not separate two references.
    private abstract class StripeRing : CacheLinePadded
    {
        internal readonly Cell[] Cells;
        internal readonly int Mask;
        internal readonly int Capacity;
#pragma warning disable CS0169 // The field is only there to occupy space.
        private readonly CacheLinePad _ringPad;
#pragma warning restore CS0169

        protected StripeRing(int capacity)
        {
            // The directly exchanged item replaces one ring cell in the exact capacity.
            Capacity = capacity - 1;
            int length = 1;
            while (length < Capacity)
            {
                length <<= 1;
            }

            Cells = new Cell[length];
            Mask = length - 1;
            for (int i = 0; i < Cells.Length; i++)
            {
                Cells[i].Sequence = i;
            }
        }
    }

    private abstract class StripeFastItem : StripeRing
    {
        internal T? FastItem;
#pragma warning disable CS0169 // The field is only there to occupy space.
        private readonly CacheLinePad _fastItemPad;
#pragma warning restore CS0169

        protected StripeFastItem(int capacity)
            : base(capacity)
        {
        }
    }

    private abstract class StripeHead : StripeFastItem
    {
        internal long Head;
        internal long CachedTail;
#pragma warning disable CS0169 // The field is only there to occupy space.
        private readonly CacheLinePad _headPad;
#pragma warning restore CS0169

        protected StripeHead(int capacity)
            : base(capacity)
        {
        }
    }

    private abstract class Stripe : StripeHead
    {
        internal long Tail;
        internal long CachedHead;

        protected Stripe(int capacity)
            : base(capacity)
        {
        }
    }

    private sealed class PaddedStripe : Stripe
    {
#pragma warning disable CS0169 // The field is only there to occupy space.
        private readonly CacheLinePad _trailingPad;
#pragma warning restore CS0169

        internal PaddedStripe(int capacity)
            : base(capacity)
        {
        }
    }

    private struct Cell
    {
        internal T? Item;
        internal long Sequence;
    }
}
