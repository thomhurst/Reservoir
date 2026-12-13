using System.Text;

namespace Reservoir.Tests;

public class CollectionRetentionTests
{
    private const int TrimCapacityLimit = 16;

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task ListRentalsShareRetentionAsync(bool returnManualFirst)
    {
        var pool = new ListPool<int>(maxRetainedCapacity: 64, maxCapacity: 1);

        await CheckSharedRetentionAsync<List<int>>(pool.Rent, pool.Return, use =>
        {
            using ListPool<int>.Lease lease = pool.RentScoped(out List<int> item);
            use(item);
            return item;
        }, item => item.Add(1), item => item.Count, returnManualFirst);
    }

    [Test]
    [Arguments(true, true)]
    [Arguments(true, false)]
    [Arguments(false, true)]
    [Arguments(false, false)]
    public async Task ListRetentionUsesCapacityAtReturnAsync(bool manualFirst, bool trim)
    {
        const int CapacityLimit = 16;
        var pool = new ListPool<int>(maxRetainedCapacity: CapacityLimit, maxCapacity: 1);

        (List<int> original, int capacity, int count) = UseList(manualFirst, list =>
        {
            for (int i = 0; i < 64; i++)
            {
                list.Add(i);
            }

            list.RemoveRange(4, 60);

            if (trim)
            {
                list.TrimExcess();
            }

            return (list, list.Capacity, list.Count);
        });

        (List<int> next, int initialCount) = UseList(!manualFirst, list => (list, list.Count));

        await Assert.That(count).IsEqualTo(4);
        await Assert.That(initialCount).IsEqualTo(0);

        if (trim)
        {
            await Assert.That(capacity).IsLessThanOrEqualTo(CapacityLimit);
            await Assert.That(next).IsSameReferenceAs(original);
        }
        else
        {
            await Assert.That(capacity).IsGreaterThan(CapacityLimit);
            await Assert.That(next).IsNotSameReferenceAs(original);
        }

        T UseList<T>(bool manual, Func<List<int>, T> use)
        {
            if (!manual)
            {
                using ListPool<int>.Lease lease = pool.RentScoped(out List<int> scoped);
                return use(scoped);
            }

            List<int> list = pool.Rent();

            try
            {
                return use(list);
            }
            finally
            {
                pool.Return(list);
            }
        }
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task QueueRentalsShareRetentionAsync(bool returnManualFirst)
    {
        var pool = new QueuePool<int>(maxRetainedCapacity: 64, maxCapacity: 1);

        await CheckSharedRetentionAsync<Queue<int>>(pool.Rent, pool.Return, use =>
        {
            using QueuePool<int>.Lease lease = pool.RentScoped(out Queue<int> item);
            use(item);
            return item;
        }, item => item.Enqueue(1), item => item.Count, returnManualFirst);
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task WrappedQueueIsClearedAndReusedAsync(bool manualFirst)
    {
        const int CapacityLimit = 64;
        var pool = new QueuePool<int>(maxRetainedCapacity: CapacityLimit, maxCapacity: 1);

        (Queue<int> original, int capacity, int count) = UseQueue(manualFirst, queue =>
        {
            int capacity = queue.EnsureCapacity(8);

            for (int i = 0; i < capacity; i++)
            {
                queue.Enqueue(i);
            }

            // Refill the vacated slots at the start without growing the buffer.
            for (int i = 0; i < capacity / 2; i++)
            {
                queue.Dequeue();
                queue.Enqueue(capacity + i);
            }

            return (queue, capacity, queue.Count);
        });

        (Queue<int> reused, int initialCount, bool hadStaleItem, int first, int second, bool hasMore) = UseQueue(!manualFirst, queue =>
        {
            int initialCount = queue.Count;
            bool hadStaleItem = queue.TryDequeue(out _);

            queue.Enqueue(-1);
            queue.Enqueue(-2);

            return (queue, initialCount, hadStaleItem, first: queue.Dequeue(), second: queue.Dequeue(), hasMore: queue.TryDequeue(out _));
        });

        await Assert.That(capacity).IsLessThanOrEqualTo(CapacityLimit);
        await Assert.That(count).IsEqualTo(capacity);
        await Assert.That(reused).IsSameReferenceAs(original);
        await Assert.That(initialCount).IsEqualTo(0);
        await Assert.That(hadStaleItem).IsFalse();
        await Assert.That(first).IsEqualTo(-1);
        await Assert.That(second).IsEqualTo(-2);
        await Assert.That(hasMore).IsFalse();

        T UseQueue<T>(bool manual, Func<Queue<int>, T> use)
        {
            if (!manual)
            {
                using QueuePool<int>.Lease lease = pool.RentScoped(out Queue<int> scoped);
                return use(scoped);
            }

            Queue<int> queue = pool.Rent();

            try
            {
                return use(queue);
            }
            finally
            {
                pool.Return(queue);
            }
        }
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task StackRentalsShareRetentionAsync(bool returnManualFirst)
    {
        var pool = new StackPool<int>(maxRetainedCapacity: 64, maxCapacity: 1);

        await CheckSharedRetentionAsync<Stack<int>>(pool.Rent, pool.Return, use =>
        {
            using StackPool<int>.Lease lease = pool.RentScoped(out Stack<int> item);
            use(item);
            return item;
        }, item => item.Push(1), item => item.Count, returnManualFirst);
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task PartiallyPoppedStackIsClearedAndReusedAsync(bool manualFirst)
    {
        var pool = new StackPool<int>(maxRetainedCapacity: 64, maxCapacity: 1);

        (Stack<int> original, int firstPop, int secondPop, int remaining) = UseStack(manualFirst, stack =>
        {
            for (int i = 1; i <= 12; i++)
            {
                stack.Push(i);
            }

            return (stack, stack.Pop(), stack.Pop(), stack.Count);
        });

        (Stack<int> reused, int initialCount, bool couldPeek, bool couldPop, int first, int second, bool hasMore) = UseStack(!manualFirst, stack =>
        {
            int initialCount = stack.Count;
            bool couldPeek = stack.TryPeek(out _);
            bool couldPop = stack.TryPop(out _);

            stack.Push(-1);
            stack.Push(-2);

            return (stack, initialCount, couldPeek, couldPop, stack.Pop(), stack.Pop(), stack.TryPop(out _));
        });

        await Assert.That(firstPop).IsEqualTo(12);
        await Assert.That(secondPop).IsEqualTo(11);
        await Assert.That(remaining).IsEqualTo(10);
        await Assert.That(reused).IsSameReferenceAs(original);
        await Assert.That(initialCount).IsEqualTo(0);
        await Assert.That(couldPeek).IsFalse();
        await Assert.That(couldPop).IsFalse();
        await Assert.That(first).IsEqualTo(-2);
        await Assert.That(second).IsEqualTo(-1);
        await Assert.That(hasMore).IsFalse();

        T UseStack<T>(bool manual, Func<Stack<int>, T> use)
        {
            if (!manual)
            {
                using StackPool<int>.Lease lease = pool.RentScoped(out Stack<int> scoped);
                return use(scoped);
            }

            Stack<int> stack = pool.Rent();

            try
            {
                return use(stack);
            }
            finally
            {
                pool.Return(stack);
            }
        }
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task DictionaryRentalsShareRetentionAsync(bool returnManualFirst)
    {
        var pool = new DictionaryPool<int, int>(maxRetainedCapacity: 64, maxCapacity: 1);

        await CheckSharedRetentionAsync<Dictionary<int, int>>(pool.Rent, pool.Return, use =>
        {
            using DictionaryPool<int, int>.Lease lease = pool.RentScoped(out Dictionary<int, int> item);
            use(item);
            return item;
        }, item => item.Add(1, 2), item => item.Count, returnManualFirst);
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task HashSetRentalsShareRetentionAsync(bool returnManualFirst)
    {
        var pool = new HashSetPool<int>(maxRetainedCapacity: 64, maxCapacity: 1);

        await CheckSharedRetentionAsync<HashSet<int>>(pool.Rent, pool.Return, use =>
        {
            using HashSetPool<int>.Lease lease = pool.RentScoped(out HashSet<int> item);
            use(item);
            return item;
        }, item => item.Add(1), item => item.Count, returnManualFirst);
    }

    [Test]
    [Arguments(true, true)]
    [Arguments(true, false)]
    [Arguments(false, true)]
    [Arguments(false, false)]
    public async Task QueueRetentionUsesCapacityAtReturnAsync(bool manualFirst, bool trim)
    {
        var pool = new QueuePool<int>(maxRetainedCapacity: TrimCapacityLimit, maxCapacity: 1);

        await CheckTrimRetentionAsync<Queue<int>>(pool.Rent, pool.Return, use =>
        {
            using QueuePool<int>.Lease lease = pool.RentScoped(out Queue<int> item);
            use(item);
            return item;
        }, (item, key) => item.Enqueue(key), (item, _) => item.Dequeue(),
            item => item.TrimExcess(), item => item.EnsureCapacity(0), item => item.Count, manualFirst, trim);
    }

    [Test]
    [Arguments(true, true)]
    [Arguments(true, false)]
    [Arguments(false, true)]
    [Arguments(false, false)]
    public async Task StackRetentionUsesCapacityAtReturnAsync(bool manualFirst, bool trim)
    {
        var pool = new StackPool<int>(maxRetainedCapacity: TrimCapacityLimit, maxCapacity: 1);

        await CheckTrimRetentionAsync<Stack<int>>(pool.Rent, pool.Return, use =>
        {
            using StackPool<int>.Lease lease = pool.RentScoped(out Stack<int> item);
            use(item);
            return item;
        }, (item, key) => item.Push(key), (item, _) => item.Pop(),
            item => item.TrimExcess(), item => item.EnsureCapacity(0), item => item.Count, manualFirst, trim);
    }

    [Test]
    [Arguments(true, true)]
    [Arguments(true, false)]
    [Arguments(false, true)]
    [Arguments(false, false)]
    public async Task DictionaryRetentionUsesCapacityAtReturnAsync(bool manualFirst, bool trim)
    {
        var pool = new DictionaryPool<int, int>(maxRetainedCapacity: TrimCapacityLimit, maxCapacity: 1);

        await CheckTrimRetentionAsync<Dictionary<int, int>>(pool.Rent, pool.Return, use =>
        {
            using DictionaryPool<int, int>.Lease lease = pool.RentScoped(out Dictionary<int, int> item);
            use(item);
            return item;
        }, (item, key) => item.Add(key, key), (item, key) => item.Remove(key),
            item => item.TrimExcess(), item => item.EnsureCapacity(0), item => item.Count, manualFirst, trim);
    }

    [Test]
    [Arguments(true, true)]
    [Arguments(true, false)]
    [Arguments(false, true)]
    [Arguments(false, false)]
    public async Task HashSetRetentionUsesCapacityAtReturnAsync(bool manualFirst, bool trim)
    {
        var pool = new HashSetPool<int>(maxRetainedCapacity: TrimCapacityLimit, maxCapacity: 1);

        await CheckTrimRetentionAsync<HashSet<int>>(pool.Rent, pool.Return, use =>
        {
            using HashSetPool<int>.Lease lease = pool.RentScoped(out HashSet<int> item);
            use(item);
            return item;
        }, (item, key) => item.Add(key), (item, key) => item.Remove(key),
            item => item.TrimExcess(), item => item.EnsureCapacity(0), item => item.Count, manualFirst, trim);
    }

    private static async Task CheckTrimRetentionAsync<T>(
        Func<T> rent,
        Action<T> giveBack,
        Func<Action<T>, T> useScoped,
        Action<T, int> add,
        Action<T, int> remove,
        Action<T> trimExcess,
        Func<T, int> capacity,
        Func<T, int> count,
        bool manualFirst,
        bool trim) where T : class
    {
        int retainedCapacity = -1;
        int remaining = -1;
        T original = UseRental(rent, giveBack, useScoped, manualFirst, item =>
        {
            for (int key = 0; key < 64; key++)
            {
                add(item, key);
            }

            for (int key = 4; key < 64; key++)
            {
                remove(item, key);
            }

            if (trim)
            {
                trimExcess(item);
            }

            retainedCapacity = capacity(item);
            remaining = count(item);
        });

        int initialCount = -1;
        T next = UseRental(rent, giveBack, useScoped, !manualFirst, item => initialCount = count(item));

        await Assert.That(remaining).IsEqualTo(4);
        await Assert.That(initialCount).IsEqualTo(0);

        if (trim)
        {
            await Assert.That(retainedCapacity).IsLessThanOrEqualTo(TrimCapacityLimit);
            await Assert.That(next).IsSameReferenceAs(original);
        }
        else
        {
            await Assert.That(retainedCapacity).IsGreaterThan(TrimCapacityLimit);
            await Assert.That(next).IsNotSameReferenceAs(original);
        }
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task StringBuilderRentalsShareRetentionAsync(bool returnManualFirst)
    {
        var pool = new StringBuilderPool(maxRetainedCapacity: 64, maxCapacity: 1);

        await CheckSharedRetentionAsync<StringBuilder>(pool.Rent, pool.Return, use =>
        {
            using StringBuilderPool.Lease lease = pool.RentScoped(out StringBuilder item);
            use(item);
            return item;
        }, item => item.Append('x'), item => item.Length, returnManualFirst);
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task GrownStringBuilderIsClearedAndReusedAsync(bool manualFirst)
    {
        const int CapacityLimit = 4096;
        var pool = new StringBuilderPool(maxRetainedCapacity: CapacityLimit, maxCapacity: 1);

        (StringBuilder original, int initialCapacity, int grownCapacity) = UseBuilder(pool, manualFirst, builder =>
        {
            int initialCapacity = builder.Capacity;
            builder.Append('a', initialCapacity).Append('b');
            return (builder, initialCapacity, grownCapacity: builder.Capacity);
        });

        (StringBuilder reused, int length, int capacity, string text) = UseBuilder(pool, !manualFirst, builder =>
        {
            int length = builder.Length;
            int capacity = builder.Capacity;
            string text = builder.Append("fresh").ToString();
            return (builder, length, capacity, text);
        });

        await Assert.That(grownCapacity).IsGreaterThan(initialCapacity);
        await Assert.That(grownCapacity).IsLessThanOrEqualTo(CapacityLimit);
        await Assert.That(reused).IsSameReferenceAs(original);
        await Assert.That(length).IsEqualTo(0);
        await Assert.That(capacity).IsLessThanOrEqualTo(CapacityLimit);
        await Assert.That(text).IsEqualTo("fresh");
    }

    [Test]
    [Arguments(true, 32)]
    [Arguments(true, 33)]
    [Arguments(false, 32)]
    [Arguments(false, 33)]
    public async Task TruncatedStringBuilderRetentionUsesCapacityAtReturnAsync(bool manualFirst, int targetCapacity)
    {
        const int CapacityLimit = 32;
        var pool = new StringBuilderPool(maxRetainedCapacity: CapacityLimit, maxCapacity: 1);

        (StringBuilder original, int length, int capacity) = UseBuilder(pool, manualFirst, builder =>
        {
            builder.Append('x', 128);
            builder.Length = 4;
            builder.Capacity = targetCapacity;

            return (builder, builder.Length, builder.Capacity);
        });

        (StringBuilder next, int initialLength, string text) = UseBuilder(pool, !manualFirst, builder =>
        {
            int initialLength = builder.Length;
            return (builder, initialLength, builder.Append("fresh").ToString());
        });

        await Assert.That(length).IsEqualTo(4);
        await Assert.That(capacity).IsEqualTo(targetCapacity);
        await Assert.That(initialLength).IsEqualTo(0);
        await Assert.That(text).IsEqualTo("fresh");

        if (targetCapacity == CapacityLimit)
        {
            await Assert.That(next).IsSameReferenceAs(original);
        }
        else
        {
            await Assert.That(next).IsNotSameReferenceAs(original);
        }
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task ListWithZeroLimitRetainsOnlyZeroCapacityAsync(bool manualFirst)
    {
        var pool = new ListPool<int>(maxRetainedCapacity: 0, maxCapacity: 1);

        await CheckZeroLimitAsync<List<int>>(pool.Rent, pool.Return, use =>
        {
            using ListPool<int>.Lease lease = pool.RentScoped(out List<int> item);
            use(item);
            return item;
        }, item =>
        {
            item.Add(1);
            item.Clear();
        }, item => (item.Count, item.Capacity), manualFirst);
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task DictionaryWithZeroLimitRetainsOnlyZeroCapacityAsync(bool manualFirst)
    {
        var pool = new DictionaryPool<int, int>(maxRetainedCapacity: 0, maxCapacity: 1);

        await CheckZeroLimitAsync<Dictionary<int, int>>(pool.Rent, pool.Return, use =>
        {
            using DictionaryPool<int, int>.Lease lease = pool.RentScoped(out Dictionary<int, int> item);
            use(item);
            return item;
        }, item =>
        {
            item.Add(1, 1);
            item.Clear();
        }, item => (item.Count, item.EnsureCapacity(0)), manualFirst);
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task HashSetWithZeroLimitRetainsOnlyZeroCapacityAsync(bool manualFirst)
    {
        var pool = new HashSetPool<int>(maxRetainedCapacity: 0, maxCapacity: 1);

        await CheckZeroLimitAsync<HashSet<int>>(pool.Rent, pool.Return, use =>
        {
            using HashSetPool<int>.Lease lease = pool.RentScoped(out HashSet<int> item);
            use(item);
            return item;
        }, item =>
        {
            item.Add(1);
            item.Clear();
        }, item => (item.Count, item.EnsureCapacity(0)), manualFirst);
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task QueueWithZeroLimitRetainsOnlyZeroCapacityAsync(bool manualFirst)
    {
        var pool = new QueuePool<int>(maxRetainedCapacity: 0, maxCapacity: 1);

        await CheckZeroLimitAsync<Queue<int>>(pool.Rent, pool.Return, use =>
        {
            using QueuePool<int>.Lease lease = pool.RentScoped(out Queue<int> item);
            use(item);
            return item;
        }, item =>
        {
            item.Enqueue(1);
            item.Clear();
        }, item => (item.Count, item.EnsureCapacity(0)), manualFirst);
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task StackWithZeroLimitRetainsOnlyZeroCapacityAsync(bool manualFirst)
    {
        var pool = new StackPool<int>(maxRetainedCapacity: 0, maxCapacity: 1);

        await CheckZeroLimitAsync<Stack<int>>(pool.Rent, pool.Return, use =>
        {
            using StackPool<int>.Lease lease = pool.RentScoped(out Stack<int> item);
            use(item);
            return item;
        }, item =>
        {
            item.Push(1);
            item.Clear();
        }, item => (item.Count, item.EnsureCapacity(0)), manualFirst);
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task StringBuilderWithZeroLimitDiscardsEmptyBuilderAsync(bool manualFirst)
    {
        var pool = new StringBuilderPool(maxRetainedCapacity: 0, maxCapacity: 1);

        (StringBuilder original, int length, int capacity) = UseBuilder(pool, manualFirst,
            builder => (builder, builder.Length, builder.Capacity));
        StringBuilder next = UseBuilder(pool, !manualFirst, builder => builder);

        await Assert.That(length).IsEqualTo(0);
        await Assert.That(capacity).IsGreaterThan(0);
        await Assert.That(next).IsNotSameReferenceAs(original);
    }

    private static async Task CheckZeroLimitAsync<T>(
        Func<T> rent,
        Action<T> giveBack,
        Func<Action<T>, T> useScoped,
        Action<T> growAndClear,
        Func<T, (int Count, int Capacity)> measure,
        bool manualFirst) where T : class
    {
        (int Count, int Capacity) fresh = default;
        (int Count, int Capacity) cleared = default;
        T original = UseRental(rent, giveBack, useScoped, manualFirst, item => fresh = measure(item));
        T reused = UseRental(rent, giveBack, useScoped, !manualFirst, item =>
        {
            growAndClear(item);
            cleared = measure(item);
        });
        int replacementCapacity = -1;
        T replacement = UseRental(rent, giveBack, useScoped, manualFirst, item => replacementCapacity = measure(item).Capacity);

        await Assert.That(fresh.Count).IsEqualTo(0);
        await Assert.That(fresh.Capacity).IsEqualTo(0);
        await Assert.That(reused).IsSameReferenceAs(original);
        await Assert.That(cleared.Count).IsEqualTo(0);
        await Assert.That(cleared.Capacity).IsGreaterThan(0);
        await Assert.That(replacement).IsNotSameReferenceAs(reused);
        await Assert.That(replacementCapacity).IsEqualTo(0);
    }

    private static T UseRental<T>(Func<T> rent, Action<T> giveBack, Func<Action<T>, T> useScoped, bool manual, Action<T> use)
    {
        if (!manual)
        {
            return useScoped(use);
        }

        T item = rent();

        try
        {
            use(item);
            return item;
        }
        finally
        {
            giveBack(item);
        }
    }

    private static T UseBuilder<T>(StringBuilderPool pool, bool manual, Func<StringBuilder, T> use)
    {
        if (!manual)
        {
            using StringBuilderPool.Lease lease = pool.RentScoped(out StringBuilder scoped);
            return use(scoped);
        }

        StringBuilder builder = pool.Rent();

        try
        {
            return use(builder);
        }
        finally
        {
            pool.Return(builder);
        }
    }

    private static async Task CheckSharedRetentionAsync<T>(
        Func<T> rent,
        Action<T> giveBack,
        Func<Action<T>, T> useScoped,
        Action<T> populate,
        Func<T, int> count,
        bool returnManualFirst) where T : class
    {
        T original = rent();
        populate(original);
        giveBack(original);

        int scopedCount = -1;
        T fromManual = useScoped(item =>
        {
            scopedCount = count(item);
            populate(item);
        });

        T manual = rent();
        int manualCount = count(manual);
        populate(manual);
        T scoped = useScoped(item =>
        {
            populate(item);

            if (returnManualFirst)
            {
                giveBack(manual);
            }
        });

        if (!returnManualFirst)
        {
            giveBack(manual);
        }

        T nextManual = rent();
        int nextManualCount = count(nextManual);
        int nextScopedCount = -1;
        T nextScoped = useScoped(item => nextScopedCount = count(item));
        giveBack(nextManual);

        await Assert.That(fromManual).IsSameReferenceAs(original);
        await Assert.That(scopedCount).IsEqualTo(0);
        await Assert.That(manual).IsSameReferenceAs(fromManual);
        await Assert.That(manualCount).IsEqualTo(0);
        await Assert.That(scoped).IsNotSameReferenceAs(manual);
        await Assert.That(nextScoped).IsNotSameReferenceAs(nextManual);
        await Assert.That(nextManualCount).IsEqualTo(0);
        await Assert.That(nextScopedCount).IsEqualTo(0);

        bool reusedManual = ReferenceEquals(nextManual, manual) || ReferenceEquals(nextScoped, manual);
        bool reusedScoped = ReferenceEquals(nextManual, scoped) || ReferenceEquals(nextScoped, scoped);
        await Assert.That(reusedManual ^ reusedScoped).IsTrue();
    }
}
