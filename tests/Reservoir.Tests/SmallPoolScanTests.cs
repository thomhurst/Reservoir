using System.Reflection;

namespace Reservoir.Tests;

public class SmallPoolScanTests
{
    [Test]
    [Arguments(1)]
    [Arguments(2)]
    [Arguments(3)]
    [Arguments(8)]
    [Arguments(31)]
    [Arguments(32)]
    [Arguments(63)]
    [Arguments(64)]
    public async Task EveryHomeSlotRetainsAndDrainsExactCapacity(int capacity)
    {
        int destroyed = 0;
        for (int home = 0; home < capacity; home++)
        {
            destroyed += VerifyHomeSlot(capacity, home);
        }

        await Assert.That(destroyed).IsEqualTo(capacity * (capacity + 1));
    }

    [Test]
    [Arguments(1)]
    [Arguments(3)]
    [Arguments(32)]
    public async Task AnyScanCursorRetainsAndDrainsExactCapacity(int capacity)
    {
        // The cursor is shared by every small pool, so it can hold a slot of a larger pool,
        // a slot of this one, or the unset value; each must still scan every retained slot.
        int previous = SmallPoolScanCursor.Value;
        int destroyed = 0;
        int cursors = 0;
        try
        {
            for (int value = 0; value <= 8 * (capacity + 4); value += 8)
            {
                for (int home = 0; home < capacity; home++)
                {
                    SmallPoolScanCursor.Value = value;
                    destroyed += VerifyHomeSlot(capacity, home);
                }

                cursors++;
            }
        }
        finally
        {
            SmallPoolScanCursor.Value = previous;
        }

        await Assert.That(destroyed).IsEqualTo(cursors * capacity * (capacity + 1));
    }

    [Test]
    [Arguments(32, 5, 20)]
    [Arguments(32, 20, 5)]
    [Arguments(32, 0, 31)]
    [Arguments(32, 31, 0)]
    [Arguments(3, 1, 2)]
    public async Task SlowScansRecordAndResumeFromTheSlotTheyHit(int capacity, int home, int remote)
    {
        // Models a sparse handoff: another thread keeps returning to its own home slot while this
        // thread rents from an empty home. The cursor must name that remote slot, so the next slow
        // rent probes it first, and a slow return must name the slot it filled.
        using var pool = new ObjectPool<Item, Policy>(maxCapacity: capacity);
        FieldInfo affinity = typeof(ObjectPool<Item, Policy>)
            .GetField("s_threadStripe", BindingFlags.NonPublic | BindingFlags.Static)!;
        object? previousStripe = affinity.GetValue(null);
        int previousCursor = SmallPoolScanCursor.Value;
        var rentCursors = new List<int>();
        var rented = new List<Item>();
        var returned = new List<Item>();
        int returnCursor;
        int homeOccupant;
        try
        {
            SmallPoolScanCursor.Value = 0;
            for (int round = 0; round < 3; round++)
            {
                var handedOff = new Item();
                returned.Add(handedOff);
                affinity.SetValue(null, StripeFor(pool, remote));
                pool.Return(handedOff);
                affinity.SetValue(null, StripeFor(pool, home));
                rented.Add(pool.Rent());
                rentCursors.Add(SmallPoolScanCursor.Value);
            }

            // Fill home and the remote slot, then return again at home: the displaced object
            // fills upward from the cursor, past the occupied remote slot, wrapping at the end.
            affinity.SetValue(null, StripeFor(pool, home));
            var first = new Item();
            var second = new Item();
            pool.Return(first);
            affinity.SetValue(null, StripeFor(pool, remote));
            pool.Return(new Item());
            affinity.SetValue(null, StripeFor(pool, home));
            pool.Return(second);
            returnCursor = SmallPoolScanCursor.Value;
            homeOccupant = ReferenceEquals(pool.Rent(), second) ? 1 : 0;
        }
        finally
        {
            affinity.SetValue(null, previousStripe);
            SmallPoolScanCursor.Value = previousCursor;
        }

        int remoteIndex = SlotIndex(remote);
        int filled = (remote + 1) % capacity;
        if (filled == home)
        {
            filled = (filled + 1) % capacity;
        }

        int expectedReturn = SlotIndex(filled);

        await Assert.That(rented).IsEquivalentTo(returned);
        await Assert.That(rentCursors).IsEquivalentTo(new[] { remoteIndex, remoteIndex, remoteIndex });
        await Assert.That(returnCursor).IsEqualTo(expectedReturn);
        await Assert.That(homeOccupant).IsEqualTo(1);
    }

    private static int SlotIndex(int slot)
    {
        // Mirrors the pool layout: the first slot starts one 8-element stride into the array.
        return 8 + (slot * 8);
    }

    private static uint StripeFor(ObjectPool<Item, Policy> pool, int home)
    {
        // Ordinal zero would mix to the unassigned marker, so start at one as threads do.
        uint ordinal = 1;
        while (pool.GetAffinityIndex(ordinal) != home)
        {
            ordinal++;
        }

        return ObjectPool<Item, Policy>.MixStripe(ordinal);
    }

    private static int VerifyHomeSlot(int capacity, int home)
    {
        using var pool = new ObjectPool<Item, Policy>(maxCapacity: capacity);
        FieldInfo affinity = typeof(ObjectPool<Item, Policy>)
            .GetField("s_threadStripe", BindingFlags.NonPublic | BindingFlags.Static)!;
        object? previous = affinity.GetValue(null);
        // Ordinal zero would mix to the unassigned marker, so start at one as threads do.
        uint ordinal = 1;
        while (pool.GetAffinityIndex(ordinal) != home)
        {
            ordinal++;
        }

        affinity.SetValue(null, ObjectPool<Item, Policy>.MixStripe(ordinal));
        try
        {
            var items = new Item[capacity + 1];
            for (int i = 0; i < items.Length; i++)
            {
                items[i] = pool.Rent();
            }

            foreach (Item item in items)
            {
                pool.Return(item);
            }

            if (items[^1].DisposeCount != 1)
            {
                throw new InvalidOperationException("A full pool did not destroy the excess return exactly once.");
            }

            var retained = new HashSet<Item>();
            for (int i = 0; i < capacity; i++)
            {
                Item item = pool.Rent();
                if (!retained.Add(item) || item.DisposeCount != 0)
                {
                    throw new InvalidOperationException("A scan rented a duplicate or destroyed item.");
                }
            }

            if (!retained.SetEquals(items.Take(capacity)))
            {
                throw new InvalidOperationException("A scan missed a retained slot.");
            }

            Item miss = pool.Rent();
            if (retained.Contains(miss))
            {
                throw new InvalidOperationException("An empty pool returned an outstanding rental.");
            }

            miss.Dispose();
            foreach (Item item in retained)
            {
                pool.Return(item);
            }

            pool.Clear();
            if (items.Any(item => item.DisposeCount != 1))
            {
                throw new InvalidOperationException("Clear did not destroy every retained item exactly once.");
            }

            return items.Sum(item => item.DisposeCount);
        }
        finally
        {
            affinity.SetValue(null, previous);
        }
    }

    private sealed class Item : IDisposable
    {
        internal int DisposeCount;

        public void Dispose()
        {
            DisposeCount++;
        }
    }

    private readonly struct Policy : IPooledObjectPolicy<Item>
    {
        public Item Create()
        {
            return new();
        }

        public bool TryReset(Item item)
        {
            return true;
        }

        public void Destroy(Item item)
        {
            item.Dispose();
        }
    }
}
