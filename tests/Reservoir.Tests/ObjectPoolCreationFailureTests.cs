namespace Reservoir.Tests;

public class ObjectPoolCreationFailureTests
{
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task RentalRecoversAfterFactoryThrows(bool scoped)
    {
        var state = new CreationState();
        using var pool = new ObjectPool<Item>(state.Create, maxCapacity: 1);

        Item RentAndReturn()
        {
            if (scoped)
            {
                using PooledLease<Item> lease = pool.RentScoped();
                return lease.Value;
            }

            Item item = pool.Rent();
            pool.Return(item);
            return item;
        }

        await AssertRecovery(state, RentAndReturn);
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task RentalRecoversAfterStructPolicyThrows(bool scoped)
    {
        var state = new CreationState();
        using var pool = new ObjectPool<Item, Policy>(new Policy(state), maxCapacity: 1);

        Item RentAndReturn()
        {
            if (scoped)
            {
                using PooledLease<Item, Policy> lease = pool.RentScoped();
                return lease.Value;
            }

            Item item = pool.Rent();
            pool.Return(item);
            return item;
        }

        await AssertRecovery(state, RentAndReturn);
        await Assert.That(state.ResetCount).IsEqualTo(2);
    }

    private static async Task AssertRecovery(CreationState state, Func<Item> rentAndReturn)
    {
        InvalidOperationException? actual = await Assert.That(rentAndReturn).Throws<InvalidOperationException>();

        await Assert.That(actual).IsSameReferenceAs(state.Failure);
        await Assert.That(state.Attempts).IsEqualTo(1);
        await Assert.That(state.ResetCount).IsEqualTo(0);
        await Assert.That(state.DestroyCount).IsEqualTo(0);
        await Assert.That(state.Item.DisposeCount).IsEqualTo(0);

        Item retry = rentAndReturn();
        Item reused = rentAndReturn();

        await Assert.That(retry).IsSameReferenceAs(state.Item);
        await Assert.That(reused).IsSameReferenceAs(retry);
        await Assert.That(state.Attempts).IsEqualTo(2);
        await Assert.That(state.DestroyCount).IsEqualTo(0);
        await Assert.That(state.Item.DisposeCount).IsEqualTo(0);
    }

    private sealed class CreationState
    {
        internal readonly InvalidOperationException Failure = new();
        internal readonly Item Item = new();
        internal int Attempts;
        internal int ResetCount;
        internal int DestroyCount;

        internal Item Create()
        {
            Attempts++;

            if (Attempts == 1)
            {
                throw Failure;
            }

            return Item;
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

    private readonly struct Policy(CreationState state) : IPooledObjectPolicy<Item>
    {
        public Item Create()
        {
            return state.Create();
        }

        public bool TryReset(Item obj)
        {
            state.ResetCount++;
            return true;
        }

        public void Destroy(Item obj)
        {
            state.DestroyCount++;
        }
    }
}
