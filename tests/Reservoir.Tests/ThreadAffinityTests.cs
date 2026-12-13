using System.Reflection;

namespace Reservoir.Tests;

public class ThreadAffinityTests
{
    [Test]
    public async Task ThreadKeepsOneOrdinalAcrossBothForms()
    {
        (uint Ordinal, uint Mixed, uint OrdinalAgain) observed = await OnDedicatedThread(() =>
        {
            uint mixed = ThreadAffinity.MixedStripe;
            uint ordinal = ThreadAffinity.Ordinal;
            return (ordinal, mixed, ThreadAffinity.Ordinal);
        });

        await Assert.That(observed.Mixed).IsNotEqualTo(0u);
        await Assert.That(observed.Mixed).IsEqualTo(ThreadAffinity.MixStripe(observed.Ordinal + 1));
        await Assert.That(observed.OrdinalAgain).IsEqualTo(observed.Ordinal);
    }

    [Test]
    public async Task StoreOrdinalFirstStillYieldsMatchingMixedStripe()
    {
        (uint Ordinal, uint Mixed) observed = await OnDedicatedThread(() =>
        {
            uint ordinal = ThreadAffinity.Ordinal;
            return (ordinal, ThreadAffinity.MixedStripe);
        });

        await Assert.That(observed.Mixed).IsEqualTo(ThreadAffinity.MixStripe(observed.Ordinal + 1));
    }

    [Test]
    public async Task ConcurrentThreadsReceiveDistinctOrdinals()
    {
        const int ThreadCount = 16;
        uint[] ordinals = new uint[ThreadCount];
        using Barrier start = new(ThreadCount);
        Thread[] threads = Enumerable.Range(0, ThreadCount).Select(index => new Thread(() =>
        {
            start.SignalAndWait();
            ordinals[index] = ThreadAffinity.Ordinal;
        })).ToArray();

        foreach (Thread thread in threads)
        {
            thread.Start();
        }

        foreach (Thread thread in threads)
        {
            thread.Join();
        }

        await Assert.That(ordinals.Distinct().Count()).IsEqualTo(ThreadCount);
    }

    [Test]
    public async Task PoolsOfDifferentTypesShareTheThreadAffinity()
    {
        bool shared = await OnDedicatedThread(() =>
        {
            FieldInfo mixedField = typeof(ThreadAffinity)
                .GetField("s_mixedStripe", BindingFlags.NonPublic | BindingFlags.Static)!;
            using ObjectPool<First> first = new(() => new First(), maxCapacity: 8);
            first.Return(first.Rent());
            uint afterFirst = (uint)mixedField.GetValue(null)!;
            using ObjectPool<Second> second = new(() => new Second(), maxCapacity: 8);
            second.Return(second.Rent());
            uint afterSecond = (uint)mixedField.GetValue(null)!;
            return afterFirst != 0 && afterFirst == afterSecond;
        });

        await Assert.That(shared).IsTrue();
    }

    // No awaits inside these actions: thread-static state must stay on one fresh thread.
    private static Task<TResult> OnDedicatedThread<TResult>(Func<TResult> action)
    {
        return Task.Factory.StartNew(
            action,
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default);
    }

    private sealed class First;

    private sealed class Second;
}
