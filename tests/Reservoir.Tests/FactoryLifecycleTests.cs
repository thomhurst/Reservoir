namespace Reservoir.Tests;

public class FactoryLifecycleTests
{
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

    private sealed class Item : IDisposable
    {
        internal int DestroyCount;

        public void Dispose()
        {
            DestroyCount++;
        }
    }
}
