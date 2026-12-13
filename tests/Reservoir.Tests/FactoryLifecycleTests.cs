namespace Reservoir.Tests;

public class FactoryLifecycleTests
{
    [Test]
    [Arguments("manual", "overflow")]
    [Arguments("manual", "disposed")]
    [Arguments("scoped", "overflow")]
    [Arguments("scoped", "disposed")]
    public async Task FactoryReturnPropagatesDisposeFailureOnce(string rental, string reason)
    {
        using var pool = new ObjectPool<FailingItem>(() => new FailingItem(), maxCapacity: 1);
        bool scoped = rental == "scoped";
        PooledLease<FailingItem> lease = scoped ? pool.RentScoped() : default;
        PooledLease<FailingItem> copy = lease;
        FailingItem item = scoped ? lease.Value : pool.Rent();
        var failure = new InvalidOperationException("Dispose failed.");
        item.Failure = failure;
        FailingItem? retained = null;

        if (reason == "overflow")
        {
            retained = pool.Rent();
            pool.Return(retained);
        }
        else
        {
            pool.Dispose();
        }

        InvalidOperationException? caught = null;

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

        await Assert.That(caught).IsSameReferenceAs(failure);
        await Assert.That(item.DisposeCount).IsEqualTo(1);

        if (retained is not null)
        {
            FailingItem reused = pool.Rent();

            await Assert.That(reused).IsSameReferenceAs(retained);

            pool.Return(reused);
        }
        else
        {
            await Assert.That(() => pool.Rent()).Throws<ObjectDisposedException>();
        }

        pool.Dispose();

        await Assert.That(item.DisposeCount).IsEqualTo(1);
    }

    [Test]
    [Arguments("manual")]
    [Arguments("scoped")]
    public async Task FactoryReturnsAfterDisposalDestroyOnce(string rental)
    {
        var pool = new ObjectPool<Item>(() => new Item(), maxCapacity: 1);
        Item item;
        if (rental == "manual")
        {
            item = pool.Rent();
            pool.Dispose();
            pool.Return(item);
        }
        else
        {
            PooledLease<Item> lease = pool.RentScoped(out item);
            PooledLease<Item> copy = lease;
            pool.Dispose();
            lease.Dispose();
            copy.Dispose();
        }

        await Assert.That(item.DestroyCount).IsEqualTo(1);
    }

    [Test]
    [Arguments("manual")]
    [Arguments("scoped")]
    public async Task FactoryReturnsPreserveResettableItemState(string rental)
    {
        using var pool = new ObjectPool<ResettableItem>(() => new ResettableItem(), maxCapacity: 1);
        ResettableItem item;

        if (rental == "manual")
        {
            item = pool.Rent();
            item.Marker = 42;
            pool.Return(item);
        }
        else
        {
            using PooledLease<ResettableItem> lease = pool.RentScoped(out item);
            item.Marker = 42;
        }

        ResettableItem reused = pool.Rent();

        await Assert.That(reused).IsSameReferenceAs(item);
        await Assert.That(reused.Marker).IsEqualTo(42);
        await Assert.That(item.ResetCount).IsEqualTo(0);
        await Assert.That(item.DisposeCount).IsEqualTo(0);

        pool.Return(reused);
        pool.Clear();

        await Assert.That(item.DisposeCount).IsEqualTo(1);
        await Assert.That(item.ResetCount).IsEqualTo(0);
    }

    [Test]
    public async Task FactoryReturnStillDestroysExcessAndClearDestroysRetained()
    {
        using var pool = new ObjectPool<Item>(() => new Item(), maxCapacity: 1);
        Item retained = pool.Rent();
        Item excess = pool.Rent();
        pool.Return(retained);
        pool.Return(excess);
        int beforeClear = retained.DestroyCount;
        pool.Clear();

        await Assert.That(beforeClear).IsEqualTo(0);
        await Assert.That(retained.DestroyCount).IsEqualTo(1);
        await Assert.That(excess.DestroyCount).IsEqualTo(1);
    }

    [Test]
    [Arguments("manual")]
    [Arguments("scoped")]
    public async Task RentAfterDisposalThrowsWithoutCreating(string rental)
    {
        int created = 0;
        var pool = new ObjectPool<Item>(
            () =>
            {
                created++;
                return new Item();
            },
            maxCapacity: 1);
        pool.Dispose();

        if (rental == "manual")
        {
            await Assert.That(() => pool.Rent()).Throws<ObjectDisposedException>();
        }
        else
        {
            await Assert.That(() => pool.RentScoped().Dispose()).Throws<ObjectDisposedException>();
        }

        await Assert.That(created).IsEqualTo(0);
    }

    [Test]
    public async Task MaximumRetainedReportsConfiguredCapacity()
    {
        await Assert.That(new ObjectPool<Item>(() => new Item(), maxCapacity: 3).MaximumRetained).IsEqualTo(3);
        await Assert.That(ObjectPool<Item>.DefaultMaximumRetained)
            .IsEqualTo(Math.Max(32, 2 * Environment.ProcessorCount));
    }

    private sealed class ResettableItem : IResettable, IDisposable
    {
        internal int Marker;
        internal int ResetCount;
        internal int DisposeCount;

        public bool TryReset()
        {
            ResetCount++;
            return false;
        }

        public void Dispose()
        {
            DisposeCount++;
        }
    }

    private sealed class FailingItem : IDisposable
    {
        internal InvalidOperationException? Failure;
        internal int DisposeCount;

        public void Dispose()
        {
            DisposeCount++;

            if (Failure is not null)
            {
                throw Failure;
            }
        }
    }

    private sealed class Item : IDisposable
    {
        internal int DestroyCount;

        public void Dispose()
        {
            DestroyCount++;
        }
    }
}
