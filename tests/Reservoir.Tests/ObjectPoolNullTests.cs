namespace Reservoir.Tests;

public class ObjectPoolNullTests
{
    [Test]
    public async Task ConstructorsRejectNullPolicy()
    {
        IPooledObjectPolicy<object> policy = null!;

        ArgumentNullException? implicitCapacity = await Assert.That(() => new ObjectPool<object>(policy))
            .Throws<ArgumentNullException>();
        ArgumentNullException? explicitCapacity = await Assert.That(() => new ObjectPool<object>(policy, maxCapacity: 1))
            .Throws<ArgumentNullException>();

        await Assert.That(implicitCapacity?.ParamName).IsEqualTo("policy");
        await Assert.That(explicitCapacity?.ParamName).IsEqualTo("policy");
    }

    [Test]
    public async Task ConstructorsRejectNullFactory()
    {
        Func<object> factory = null!;

        ArgumentNullException? implicitCapacity = await Assert.That(() => new ObjectPool<object>(factory))
            .Throws<ArgumentNullException>();
        ArgumentNullException? explicitCapacity = await Assert.That(() => new ObjectPool<object>(factory, maxCapacity: 1))
            .Throws<ArgumentNullException>();

        await Assert.That(implicitCapacity?.ParamName).IsEqualTo("factory");
        await Assert.That(explicitCapacity?.ParamName).IsEqualTo("factory");
    }

    [Test]
    public async Task ReturnRejectsNullBeforeReset()
    {
        var state = new PolicyState();
        using var pool = new ObjectPool<object>(new Policy(state));

        await Assert.That(() => pool.Return(null!)).Throws<ArgumentNullException>();
        await Assert.That(state.ResetCount).IsEqualTo(0);
    }

    [Test]
    public async Task StructPolicyReturnRejectsNullBeforeReset()
    {
        var state = new PolicyState();
        using var pool = new ObjectPool<object, Policy>(new Policy(state));

        await Assert.That(() => pool.Return(null!)).Throws<ArgumentNullException>();
        await Assert.That(state.ResetCount).IsEqualTo(0);
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task RentalRecoversAfterNullFactoryResult(bool scoped)
    {
        var state = new PolicyState();
        using var pool = new ObjectPool<object>(state.Create);

        object actual;

        if (scoped)
        {
            await Assert.That(() => pool.RentScoped()).Throws<InvalidOperationException>();

            using PooledLease<object> lease = pool.RentScoped();
            actual = lease.Value;
        }
        else
        {
            await Assert.That(pool.Rent).Throws<InvalidOperationException>();
            actual = pool.Rent();
            pool.Return(actual);
        }

        await Assert.That(actual).IsSameReferenceAs(state.Item);
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task RentalRecoversAfterNullStructPolicyResult(bool scoped)
    {
        var state = new PolicyState();
        using var pool = new ObjectPool<object, Policy>(new Policy(state));

        object actual;

        if (scoped)
        {
            await Assert.That(() => pool.RentScoped()).Throws<InvalidOperationException>();

            using PooledLease<object, Policy> lease = pool.RentScoped();
            actual = lease.Value;
        }
        else
        {
            await Assert.That(pool.Rent).Throws<InvalidOperationException>();
            actual = pool.Rent();
            pool.Return(actual);
        }

        await Assert.That(actual).IsSameReferenceAs(state.Item);
    }

    private sealed class PolicyState
    {
        private bool _created;

        internal readonly object Item = new();
        internal int ResetCount;

        internal object Create()
        {
            if (_created)
            {
                return Item;
            }

            _created = true;
            return null!;
        }
    }

    private readonly struct Policy(PolicyState state) : IPooledObjectPolicy<object>
    {
        public object Create()
        {
            return state.Create();
        }

        public bool TryReset(object obj)
        {
            state.ResetCount++;
            return true;
        }

        public void Destroy(object obj)
        {
        }
    }
}
