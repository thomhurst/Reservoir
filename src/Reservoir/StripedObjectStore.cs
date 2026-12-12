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

    // One-based index of the last successful remote stripe. Only cache affinity, never items or
    // store references; another store of the same T can reuse this hint with a different size.
    [ThreadStatic]
    private static int s_lastRentStripe;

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

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool TryPop(out T? item)
    {
        int start = GetStartStripe();
        if (TryPopAt(start, out item))
        {
            return true;
        }

        return TryPopSlow(start, out item);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private bool TryPopSlow(int start, out T? item)
    {
        // A completion thread often returns to the same remote stripe repeatedly. Try that
        // location before scanning, while keeping same-thread reuse on the home stripe.
        int hint = s_lastRentStripe - 1;
        if ((uint)hint < (uint)_stripes.Length && hint != start && TryPopAt(hint, out item))
        {
            return true;
        }

        int index = start;
        for (int i = 1; i < _stripes.Length; i++)
        {
            if (++index == _stripes.Length)
            {
                index = 0;
            }

            if (TryPopAt(index, out item))
            {
                s_lastRentStripe = index + 1;
                return true;
            }
        }

        item = null;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool TryPopAt(int index, out T? item)
    {
        Stripe stripe = _stripes[index];
        T? observed = Volatile.Read(ref stripe.FastItem);
        if (observed is not null
            && ReferenceEquals(Interlocked.CompareExchange(ref stripe.FastItem, null, observed), observed))
        {
            item = observed;
            return true;
        }

        return TryPop(stripe, out item);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool TryPush(T item)
    {
        int stripeIndex = GetStartStripe();

        for (int i = 0; i < _stripes.Length; i++)
        {
            Stripe stripe = _stripes[stripeIndex];
            // Test before the exchange so an occupied direct slot costs a shared read instead of
            // a failed locked operation that steals the line from the stripe's other users.
            if ((Volatile.Read(ref stripe.FastItem) is null
                    && Interlocked.CompareExchange(ref stripe.FastItem, item, null) is null)
                || TryPush(stripe, item))
            {
                return true;
            }

            if (++stripeIndex == _stripes.Length)
            {
                stripeIndex = 0;
            }
        }

        return false;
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
    private static bool TryPop(Stripe stripe, out T? item)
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
                    item = null;
                    return false;
                }

                Volatile.Write(ref stripe.CachedTail, tail);
            }
        }
        else if (Volatile.Read(ref stripe.Tail) == position)
        {
            item = null;
            return false;
        }

        return TryPopNonEmpty(stripe, position, out item);
    }

    private static bool TryPopNonEmpty(Stripe stripe, long position, out T? item)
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
                    item = cell.Item;
                    cell.Item = null;
                    Volatile.Write(ref cell.Sequence, position + mask + 1);
                    return item is not null;
                }

                position = observed;
            }
            else if (difference < 0)
            {
                if (Volatile.Read(ref stripe.Tail) == position)
                {
                    item = null;
                    return false;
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

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryPush(Stripe stripe, T item)
    {
        // Reject a full stripe before loading the cell array or setting up the retry loop.
        long position = Volatile.Read(ref stripe.Tail);
        return HasRoom(stripe, position) && TryPushWithRoom(stripe, item, position);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool HasRoom(Stripe stripe, long position)
    {
        int capacity = stripe.Capacity;
        if (IntPtr.Size == 8 && position - Volatile.Read(ref stripe.CachedHead) < capacity)
        {
            return true;
        }

        // The ring rounds up to a power of two. Check the exact capacity against the live
        // head before rejecting a return, even when the cached head suggests a full ring.
        long head = Volatile.Read(ref stripe.Head);
        if (position - head >= capacity)
        {
            return false;
        }

        if (IntPtr.Size == 8)
        {
            Volatile.Write(ref stripe.CachedHead, head);
        }

        return true;
    }

    private static bool TryPushWithRoom(Stripe stripe, T item, long position)
    {
        Cell[] cells = stripe.Cells;
        int mask = stripe.Mask;
        SpinWait spinner = default;
        do
        {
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
        while (HasRoom(stripe, position));

        return false;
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
        return GetAffinityIndex(ThreadAffinity.Ordinal);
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
