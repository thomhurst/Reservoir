using System.Reflection;
using Reservoir.Benchmarks;

namespace Reservoir.Tests;

/// <summary>Covers the benchmark helper that pins worker threads to small-pool home slots.</summary>
public class SmallPoolAffinityTests
{
    [Test]
    [Arguments(8, 4, false)]
    [Arguments(8, 8, false)]
    [Arguments(32, 4, false)]
    [Arguments(32, 8, false)]
    [Arguments(8, 4, true)]
    [Arguments(8, 8, true)]
    [Arguments(32, 4, true)]
    [Arguments(32, 8, true)]
    public async Task PinnedWorkersGetDistinctOrSharedHomeSlots(int capacity, int workerCount, bool colliding)
    {
        using var pool = new ObjectPool<Item, Policy>(maxCapacity: capacity);
        var affinity = new SmallPoolAffinity(typeof(ObjectPool<Item, Policy>));
        MethodInfo getStartIndex = typeof(ObjectPool<Item, Policy>)
            .GetMethod("GetStartIndex", BindingFlags.NonPublic | BindingFlags.Instance)!;
        int[] homes = new int[workerCount];

        // Thread statics are per thread, so pin and read each worker's home slot on its own thread.
        for (int worker = 0; worker < workerCount; worker++)
        {
            int index = worker;
            var thread = new Thread(() =>
            {
                affinity.Pin(SmallPoolAffinity.GetOrdinal(index, colliding));
                homes[index] = (int)getStartIndex.Invoke(pool, null)!;
            });
            thread.Start();
            thread.Join();
        }

        await Assert.That(homes.Distinct().Count()).IsEqualTo(colliding ? 1 : workerCount);
        await Assert.That(homes.All(home => home >= 0 && home < capacity)).IsTrue();
    }

    [Test]
    public async Task PinRejectsTheUnassignedOrdinal()
    {
        var affinity = new SmallPoolAffinity(typeof(ObjectPool<Item, Policy>));

        await Assert.That(() => affinity.Pin(0)).Throws<ArgumentOutOfRangeException>();
    }

    private sealed class Item;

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
        }
    }
}
