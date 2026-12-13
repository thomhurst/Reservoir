using System.Collections.Concurrent;

namespace Reservoir.Tests;

public class ScopedRentalTests
{
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task DefaultStaticPolicyLeaseRejectsValueAndPreservesLiveRental(bool disposeFirst)
    {
        using var pool = new ObjectPool<Item, Policy>(maxCapacity: 1);
        PooledLease<Item, Policy> live = pool.RentScoped(out Item rented);
        PooledLease<Item, Policy> empty = default;

        if (disposeFirst)
        {
            empty.Dispose();
            empty.Dispose();
        }

        bool threw = false;

        try
        {
            _ = empty.Value;
        }
        catch (ObjectDisposedException)
        {
            threw = true;
        }

        bool stillOwned = ReferenceEquals(live.Value, rented);
        live.Dispose();

        await Assert.That(threw).IsTrue();
        await Assert.That(stillOwned).IsTrue();
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task DefaultRuntimePolicyLeaseRejectsValueAndPreservesLiveRental(bool disposeFirst)
    {
        using var pool = new ObjectPool<Item>(new Policy(), maxCapacity: 1);
        PooledLease<Item> live = pool.RentScoped(out Item rented);
        PooledLease<Item> empty = default;

        if (disposeFirst)
        {
            empty.Dispose();
            empty.Dispose();
        }

        bool threw = false;

        try
        {
            _ = empty.Value;
        }
        catch (ObjectDisposedException)
        {
            threw = true;
        }

        bool stillOwned = ReferenceEquals(live.Value, rented);
        live.Dispose();

        await Assert.That(threw).IsTrue();
        await Assert.That(stillOwned).IsTrue();
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task DefaultListLeaseRejectsValueAndPreservesLiveRental(bool disposeFirst)
    {
        var pool = new ListPool<int>();
        ListPool<int>.Lease live = pool.RentScoped(out List<int> rented);
        ListPool<int>.Lease empty = default;

        if (disposeFirst)
        {
            empty.Dispose();
            empty.Dispose();
        }

        bool threw = false;

        try
        {
            _ = empty.Value;
        }
        catch (ObjectDisposedException)
        {
            threw = true;
        }

        bool stillOwned = ReferenceEquals(live.Value, rented);
        live.Dispose();

        await Assert.That(threw).IsTrue();
        await Assert.That(stillOwned).IsTrue();
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task DefaultDictionaryLeaseRejectsValueAndPreservesLiveRental(bool disposeFirst)
    {
        var pool = new DictionaryPool<int, int>();
        DictionaryPool<int, int>.Lease live = pool.RentScoped(out Dictionary<int, int> rented);
        DictionaryPool<int, int>.Lease empty = default;

        if (disposeFirst)
        {
            empty.Dispose();
            empty.Dispose();
        }

        bool threw = false;

        try
        {
            _ = empty.Value;
        }
        catch (ObjectDisposedException)
        {
            threw = true;
        }

        bool stillOwned = ReferenceEquals(live.Value, rented);
        live.Dispose();

        await Assert.That(threw).IsTrue();
        await Assert.That(stillOwned).IsTrue();
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task DefaultHashSetLeaseRejectsValueAndPreservesLiveRental(bool disposeFirst)
    {
        var pool = new HashSetPool<int>();
        HashSetPool<int>.Lease live = pool.RentScoped(out HashSet<int> rented);
        HashSetPool<int>.Lease empty = default;

        if (disposeFirst)
        {
            empty.Dispose();
            empty.Dispose();
        }

        bool threw = false;

        try
        {
            _ = empty.Value;
        }
        catch (ObjectDisposedException)
        {
            threw = true;
        }

        bool stillOwned = ReferenceEquals(live.Value, rented);
        live.Dispose();

        await Assert.That(threw).IsTrue();
        await Assert.That(stillOwned).IsTrue();
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task DefaultQueueLeaseRejectsValueAndPreservesLiveRental(bool disposeFirst)
    {
        var pool = new QueuePool<int>();
        QueuePool<int>.Lease live = pool.RentScoped(out Queue<int> rented);
        QueuePool<int>.Lease empty = default;

        if (disposeFirst)
        {
            empty.Dispose();
            empty.Dispose();
        }

        bool threw = false;

        try
        {
            _ = empty.Value;
        }
        catch (ObjectDisposedException)
        {
            threw = true;
        }

        bool stillOwned = ReferenceEquals(live.Value, rented);
        live.Dispose();

        await Assert.That(threw).IsTrue();
        await Assert.That(stillOwned).IsTrue();
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task DefaultStackLeaseRejectsValueAndPreservesLiveRental(bool disposeFirst)
    {
        var pool = new StackPool<int>();
        StackPool<int>.Lease live = pool.RentScoped(out Stack<int> rented);
        StackPool<int>.Lease empty = default;

        if (disposeFirst)
        {
            empty.Dispose();
            empty.Dispose();
        }

        bool threw = false;

        try
        {
            _ = empty.Value;
        }
        catch (ObjectDisposedException)
        {
            threw = true;
        }

        bool stillOwned = ReferenceEquals(live.Value, rented);
        live.Dispose();

        await Assert.That(threw).IsTrue();
        await Assert.That(stillOwned).IsTrue();
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task DefaultStringBuilderLeaseRejectsValueAndPreservesLiveRental(bool disposeFirst)
    {
        var pool = new StringBuilderPool();
        StringBuilderPool.Lease live = pool.RentScoped(out System.Text.StringBuilder rented);
        StringBuilderPool.Lease empty = default;

        if (disposeFirst)
        {
            empty.Dispose();
            empty.Dispose();
        }

        bool threw = false;

        try
        {
            _ = empty.Value;
        }
        catch (ObjectDisposedException)
        {
            threw = true;
        }

        bool stillOwned = ReferenceEquals(live.Value, rented);
        live.Dispose();

        await Assert.That(threw).IsTrue();
        await Assert.That(stillOwned).IsTrue();
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task DefaultCancellationTokenSourceLeaseRejectsValueAndPreservesLiveRental(bool disposeFirst)
    {
        using var pool = new CancellationTokenSourcePool();
        CancellationTokenSourcePool.Lease live = pool.RentScoped(out CancellationTokenSource rented);
        CancellationTokenSourcePool.Lease empty = default;

        if (disposeFirst)
        {
            empty.Dispose();
            empty.Dispose();
        }

        bool threw = false;

        try
        {
            _ = empty.Value;
        }
        catch (ObjectDisposedException)
        {
            threw = true;
        }

        bool stillOwned = ReferenceEquals(live.Value, rented);
        live.Dispose();

        await Assert.That(threw).IsTrue();
        await Assert.That(stillOwned).IsTrue();
    }

    [Test]
    public async Task ClearPreservesIndependentLeaseOwners()
    {
        using var pool = new ObjectPool<Item, Policy>(maxCapacity: 2);
        PooledLease<Item, Policy> first = pool.RentScoped(out Item firstItem);
        PooledLease<Item, Policy> second = pool.RentScoped(out Item secondItem);
        PooledLease<Item, Policy> staleFirst = first;
        PooledLease<Item, Policy> staleSecond = second;
        PooledLease<Item, Policy> nested = pool.RentScoped(out Item idleItem);
        nested.Dispose();

        pool.Clear();
        bool activeOwnersSurvivedClear = ReferenceEquals(first.Value, firstItem)
            && ReferenceEquals(second.Value, secondItem)
            && firstItem.DestroyCount == 0 && secondItem.DestroyCount == 0;
        first.Dispose();
        second.Dispose();

        PooledLease<Item, Policy> replacementFirst = pool.RentScoped();
        PooledLease<Item, Policy> replacementSecond = pool.RentScoped();
        staleFirst.Dispose();
        staleSecond.Dispose();
        Item replacementFirstValue = replacementFirst.Value;
        Item replacementSecondValue = replacementSecond.Value;
        replacementSecond.Dispose();
        replacementFirst.Dispose();
        pool.Dispose();

        await Assert.That(activeOwnersSurvivedClear).IsTrue();
        await Assert.That(firstItem).IsNotSameReferenceAs(secondItem);
        await Assert.That(replacementFirstValue).IsNotSameReferenceAs(replacementSecondValue);
        await Assert.That(new[] { firstItem, secondItem }.Contains(replacementFirstValue)).IsTrue();
        await Assert.That(new[] { firstItem, secondItem }.Contains(replacementSecondValue)).IsTrue();
        await Assert.That(idleItem.DestroyCount).IsEqualTo(1);
        await Assert.That(firstItem.DestroyCount).IsEqualTo(1);
        await Assert.That(secondItem.DestroyCount).IsEqualTo(1);
    }

    [Test]
    public async Task StaleCopiesCannotReturnLaterRentals()
    {
        using var pool = new ObjectPool<Item, Policy>(new Policy(), maxCapacity: 1);
        PooledLease<Item, Policy> first = pool.RentScoped(out Item item);
        PooledLease<Item, Policy> stale = first;
        first.Dispose();
        PooledLease<Item, Policy> second = pool.RentScoped();
        stale.Dispose();
        Item secondValue = second.Value;
        int resetBeforeSecondReturn = item.ResetCount;
        bool staleValueThrows = false;
        try
        {
            _ = stale.Value;
        }
        catch (ObjectDisposedException)
        {
            staleValueThrows = true;
        }

        second.Dispose();

        await Assert.That(secondValue).IsSameReferenceAs(item);
        await Assert.That(resetBeforeSecondReturn).IsEqualTo(1);
        await Assert.That(staleValueThrows).IsTrue();
        await Assert.That(item.ResetCount).IsEqualTo(2);
    }

    [Test]
    public async Task RuntimePolicyLeasesPreserveOwnershipAndSharedReuse()
    {
        using var pool = new ObjectPool<Item>(new Policy(), maxCapacity: 1);
        PooledLease<Item> first = pool.RentScoped(out Item item);
        PooledLease<Item> stale = first;
        first.Dispose();
        PooledLease<Item> second = pool.RentScoped();
        stale.Dispose();
        Item secondValue = second.Value;
        int resetBeforeSecondReturn = item.ResetCount;
        second.Dispose();
        pool.Clear();

        await Assert.That(secondValue).IsSameReferenceAs(item);
        await Assert.That(resetBeforeSecondReturn).IsEqualTo(1);
        await Assert.That(item.DestroyCount).IsEqualTo(1);
    }

    [Test]
    [ParallelLimiter<ConcurrentWorkerLimit>]
    [Arguments(1)]
    [Arguments(32)]
    [Arguments(65)]
    [Arguments(256)]
    public async Task NestedRentalsAcrossThreadsKeepIdleRetentionBounded(int capacity)
    {
        const int Workers = 8;
        const int Depth = 40;
        var created = new ConcurrentBag<Item>();
        using var pool = new ObjectPool<Item, Policy>(new Policy(created), capacity);
        using var barrier = new Barrier(Workers);
        await ConcurrentTestWorkers.RunAsync(Enumerable.Range(0, Workers).Select(_ =>
            (Action<CancellationToken>)(token => RentNested(pool, Depth, barrier, token))));
        await Assert.That(created.Count).IsEqualTo(Workers * Depth);
        int retained = created.Count(item => item.DestroyCount == 0);
        await Assert.That(retained <= capacity).IsTrue();
        await Assert.That(retained > 0).IsTrue();
        await Assert.That(created.All(item => item.ResetCount == 1 && item.DestroyCount <= 1)).IsTrue();
        pool.Clear();
        await Assert.That(created.All(item => item.DestroyCount == 1)).IsTrue();
    }

    private static void RentNested(ObjectPool<Item, Policy> pool, int depth, Barrier barrier, CancellationToken token)
    {
        using PooledLease<Item, Policy> lease = pool.RentScoped();
        if (depth == 1)
        {
            ConcurrentTestWorkers.Checkpoint();
            barrier.SignalAndWait(token);
        }
        else
        {
            RentNested(pool, depth - 1, barrier, token);
        }
    }

    [Test]
    [Arguments("reject")]
    [Arguments("reset-throw")]
    [Arguments("both-throw")]
    public async Task ResetFailuresDestroyOnceAndNeverRetain(string failure)
    {
        using var pool = new ObjectPool<Item, Policy>(maxCapacity: 1);
        PooledLease<Item, Policy> lease = pool.RentScoped(out Item item);
        PooledLease<Item, Policy> copy = lease;
        item.Failure = failure;
        Exception? caught = null;
        try
        {
            lease.Dispose();
        }
        catch (Exception exception)
        {
            caught = exception;
        }

        copy.Dispose();
        await Assert.That(item.ResetCount).IsEqualTo(1);
        await Assert.That(item.DestroyCount).IsEqualTo(1);
        PooledLease<Item, Policy> next = pool.RentScoped();
        Item nextValue = next.Value;
        next.Dispose();
        await Assert.That(nextValue).IsNotSameReferenceAs(item);
        if (failure == "reject")
        {
            await Assert.That(caught).IsNull();
        }
        else if (failure == "reset-throw")
        {
            await Assert.That(caught).IsTypeOf<InvalidOperationException>();
        }
        else
        {
            await Assert.That(caught).IsTypeOf<AggregateException>();
        }
    }

    [Test]
    [Arguments(4, false)]
    [Arguments(4, true)]
    [Arguments(65, false)]
    [Arguments(65, true)]
    public async Task FullPoolDestroyFailurePreservesRetainedObjects(int capacity, bool scoped)
    {
        using var pool = new ObjectPool<Item, Policy>(maxCapacity: capacity);
        Item[] retained = Enumerable.Range(0, capacity).Select(_ => pool.Rent()).ToArray();
        PooledLease<Item, Policy> lease = scoped ? pool.RentScoped() : default;
        PooledLease<Item, Policy> copy = lease;
        Item excess = scoped ? lease.Value : pool.Rent();
        excess.DestroyFailure = new InvalidOperationException("destroy");

        foreach (Item item in retained)
        {
            pool.Return(item);
        }

        Exception? caught = null;

        try
        {
            if (scoped)
            {
                lease.Dispose();
            }
            else
            {
                pool.Return(excess);
            }
        }
        catch (InvalidOperationException exception)
        {
            caught = exception;
        }

        if (scoped)
        {
            copy.Dispose();
        }

        await Assert.That(caught).IsSameReferenceAs(excess.DestroyFailure);
        await Assert.That(excess.ResetCount).IsEqualTo(1);
        await Assert.That(excess.DestroyCount).IsEqualTo(1);

        var remaining = new HashSet<Item>(retained, ReferenceEqualityComparer.Instance);
        Item[] rented = Enumerable.Range(0, capacity).Select(_ => pool.Rent()).ToArray();

        foreach (Item item in rented)
        {
            await Assert.That(remaining.Remove(item)).IsTrue();
            await Assert.That(item.DestroyCount).IsEqualTo(0);
        }

        foreach (Item item in rented)
        {
            pool.Return(item);
        }

        pool.Dispose();

        await Assert.That(retained.All(item => item.DestroyCount == 1)).IsTrue();
        await Assert.That(excess.DestroyCount).IsEqualTo(1);
    }

    [Test]
    [Arguments(false, false)]
    [Arguments(false, true)]
    [Arguments(true, false)]
    [Arguments(true, true)]
    public async Task StaticPolicyReturnPropagatesDestroyFailureOnceAsync(bool scoped, bool disposeFirst)
    {
        using var pool = new ObjectPool<Item, Policy>(new Policy(), maxCapacity: 1);
        PooledLease<Item, Policy> lease = scoped ? pool.RentScoped() : default;
        PooledLease<Item, Policy> copy = lease;
        Item item = scoped ? lease.Value : pool.Rent();
        item.Failure = "reject";
        item.DestroyFailure = new InvalidOperationException("destroy");

        if (disposeFirst)
        {
            pool.Dispose();
        }

        Exception? caught = null;
        try
        {
            if (scoped)
            {
                lease.Dispose();
            }
            else
            {
                pool.Return(item);
            }
        }
        catch (InvalidOperationException exception)
        {
            caught = exception;
        }

        if (scoped)
        {
            copy.Dispose();
        }

        await AssertDestroyFailureAsync(item, caught, disposeFirst, pool.Rent, pool.Return, pool.Dispose);
        await Assert.That(() => pool.RentScoped()).Throws<ObjectDisposedException>();
    }

    [Test]
    [Arguments(false, false)]
    [Arguments(false, true)]
    [Arguments(true, false)]
    [Arguments(true, true)]
    public async Task RuntimePolicyReturnPropagatesDestroyFailureOnceAsync(bool scoped, bool disposeFirst)
    {
        using var pool = new ObjectPool<Item>(new Policy(), maxCapacity: 1);
        PooledLease<Item> lease = scoped ? pool.RentScoped() : default;
        PooledLease<Item> copy = lease;
        Item item = scoped ? lease.Value : pool.Rent();
        item.Failure = "reject";
        item.DestroyFailure = new InvalidOperationException("destroy");

        if (disposeFirst)
        {
            pool.Dispose();
        }

        Exception? caught = null;
        try
        {
            if (scoped)
            {
                lease.Dispose();
            }
            else
            {
                pool.Return(item);
            }
        }
        catch (InvalidOperationException exception)
        {
            caught = exception;
        }

        if (scoped)
        {
            copy.Dispose();
        }

        await AssertDestroyFailureAsync(item, caught, disposeFirst, pool.Rent, pool.Return, pool.Dispose);
        await Assert.That(() => pool.RentScoped()).Throws<ObjectDisposedException>();
    }

    private static async Task AssertDestroyFailureAsync(Item item, Exception? caught, bool disposeFirst,
        Func<Item> rent, Action<Item> returnItem, Action dispose)
    {
        await Assert.That(caught).IsSameReferenceAs(item.DestroyFailure);
        await Assert.That(item.ResetCount).IsEqualTo(disposeFirst ? 0 : 1);
        await Assert.That(item.DestroyCount).IsEqualTo(1);

        if (disposeFirst)
        {
            await Assert.That(() => rent()).Throws<ObjectDisposedException>();
        }
        else
        {
            Item replacement = rent();
            await Assert.That(replacement).IsNotSameReferenceAs(item);
            returnItem(replacement);
            Item reused = rent();
            await Assert.That(reused).IsSameReferenceAs(replacement);
            returnItem(reused);
        }

        dispose();
        dispose();
        await Assert.That(item.DestroyCount).IsEqualTo(1);
    }

    [Test]
    public async Task ClearPreservesOutstandingOwnershipAndDisposeDestroysLateReturn()
    {
        var pool = new ObjectPool<Item, Policy>(maxCapacity: 1);
        PooledLease<Item, Policy> lease = pool.RentScoped(out Item item);
        pool.Clear();
        int destroyedAfterClear = item.DestroyCount;
        pool.Dispose();
        int destroyedAfterDispose = item.DestroyCount;
        lease.Dispose();
        await Assert.That(destroyedAfterClear).IsEqualTo(0);
        await Assert.That(destroyedAfterDispose).IsEqualTo(0);
        await Assert.That(item.DestroyCount).IsEqualTo(1);
        await Assert.That(item.ResetCount).IsEqualTo(0);
        await Assert.That(() => pool.RentScoped()).Throws<ObjectDisposedException>();
    }

    [Test]
    [ParallelLimiter<ConcurrentWorkerLimit>]
    [Arguments(1)]
    [Arguments(65)]
    public async Task ConcurrentClearAndDisposeNeverExposeDestroyedItems(int capacity)
    {
        var created = new ConcurrentBag<Item>();
        using var pool = new ObjectPool<Item, Policy>(new Policy(created), capacity);
        using var start = new Barrier(5);
        await ConcurrentTestWorkers.RunAsync(Enumerable.Range(0, 4).Select(_ =>
            (Action<CancellationToken>)(token =>
            {
                for (int i = 0; i < 10000; i++)
                {
                    ConcurrentTestWorkers.Checkpoint();
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        using PooledLease<Item, Policy> lease = pool.RentScoped(out Item item);
                        if (Volatile.Read(ref item.DestroyCount) != 0 || Interlocked.Exchange(ref item.Owner, 1) != 0)
                        {
                            throw new InvalidOperationException("A destroyed or concurrently owned item was rented.");
                        }

                        if (i == 0)
                        {
                            ConcurrentTestWorkers.Checkpoint();
                            start.SignalAndWait(token);
                        }

                        Thread.SpinWait(10);
                        if (Volatile.Read(ref item.DestroyCount) != 0)
                        {
                            throw new InvalidOperationException("An outstanding item was destroyed.");
                        }

                        Volatile.Write(ref item.Owner, 0);
                    }
                    catch (ObjectDisposedException)
                    {
                        break;
                    }
                }
            })), background: token =>
            {
                ConcurrentTestWorkers.Checkpoint();
                start.SignalAndWait(token);
                for (int i = 0; i < 100 && !token.IsCancellationRequested; i++)
                {
                    ConcurrentTestWorkers.Checkpoint();
                    pool.Clear();
                    Thread.Yield();
                }

                pool.Dispose();
            });
        pool.Dispose();
        await Assert.That(created.Count >= 4).IsTrue();
        await Assert.That(created.All(item => item.DestroyCount == 1 && item.Owner == 0)).IsTrue();
    }

    private sealed class Item
    {
        internal int ResetCount;
        internal int DestroyCount;
        internal int Owner;
        internal string? Failure;
        internal InvalidOperationException? DestroyFailure;
    }

    private readonly struct Policy(ConcurrentBag<Item>? created = null) : IPooledObjectDestroyPolicy<Item>
    {
        public Item Create()
        {
            var item = new Item();
            created?.Add(item);
            return item;
        }
        public bool TryReset(Item item)
        {
            item.ResetCount++;
            if (item.Failure is "reset-throw" or "both-throw")
            {
                throw new InvalidOperationException("reset");
            }

            return item.Failure != "reject";
        }
        public void Destroy(Item item)
        {
            Interlocked.Increment(ref item.DestroyCount);
            if (item.DestroyFailure is { } failure)
            {
                throw failure;
            }

            if (item.Failure == "both-throw")
            {
                throw new ApplicationException("destroy");
            }
        }
    }
}
