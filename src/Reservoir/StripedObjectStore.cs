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
        int start = GetStartStripe();
        Stripe home = _stripes[start];
        return TryPushFast(home, item) || TryPushSlow(start, home, item);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryPushFast(Stripe stripe, T item)
    {
        // Avoid a failed locked operation when the direct slot is occupied.
        return Volatile.Read(ref stripe.FastItem) is null
            && Interlocked.CompareExchange(ref stripe.FastItem, item, null) is null;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private bool TryPushSlow(int index, Stripe home, T item)
    {
        // Finish the home stripe before probing each remaining stripe once.
        if (TryPush(home, item))
        {
            return true;
        }

        for (int i = 1; i < _stripes.Length; i++)
        {
            if (++index == _stripes.Length)
            {
                index = 0;
            }

            Stripe stripe = _stripes[index];

            if (TryPushFast(stripe, item) || TryPush(stripe, item))
            {
                return true;
            }
        }

        return false;
    }

    // Each stripe is a bounded MPMC ring (Vyukov): a per-cell sequence number tells a claimant
    // whether the cell is ready, so a pop or push owns its cell after a single head or tail CAS.
    private static bool TryPop(Stripe stripe, out T? item)
    {
        long position = Volatile.Read(ref stripe.Head);
        // An empty stripe answers from its head/tail line alone, without touching a cell.
        if (Volatile.Read(ref stripe.Tail) == position)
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
        int capacity = stripe.Capacity;
        return position - Volatile.Read(ref stripe.Head) < capacity && TryPushWithRoom(stripe, item, position, capacity);
    }

    private static bool TryPushWithRoom(Stripe stripe, T item, long position, int capacity)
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
        // The ring rounds up to a power of two. Recheck the exact capacity after every retry.
        while (position - Volatile.Read(ref stripe.Head) < capacity);

        return false;
    }

    // The index is already masked to the ring length, so the bounds check is redundant and
    // skipping it keeps the array length (on the header line) out of the loop.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ref Cell GetCell(Cell[] cells, int index)
    {
        Debug.Assert((uint)index < (uint)cells.Length);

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

    // A stripe is the unit of contention, so its hot fields get their own cache lines through the
    // base-class leading pad and the allocated subclass's trailing pad; see CacheLinePadded.
    private class Stripe : CacheLinePadded
    {
        internal readonly Cell[] Cells;
        internal readonly int Mask;
        internal readonly int Capacity;
        internal long Head;
        internal long Tail;
        internal T? FastItem;

        internal Stripe(int capacity)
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
