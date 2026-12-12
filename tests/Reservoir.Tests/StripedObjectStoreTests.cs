using System.Collections.Concurrent;

namespace Reservoir.Tests;

public class StripedObjectStoreTests
{
    [Test]
    [Arguments(65, 20, 8)]
    [Arguments(80, 20, 10)]
    [Arguments(96, 20, 12)]
    [Arguments(128, 20, 16)]
    [Arguments(256, 20, 20)]
    [Arguments(4_096, 20, 20)]
    [Arguments(4_096, 24, 24)]
    [Arguments(65_536, 40, 32)]
    public async Task StripeCountUsesEveryCapacitySupportedProcessor(
        int capacity,
        int processorLimit,
        int expected)
    {
        int stripeCount = StripedObjectStore<StoreItem>.GetStripeCount(
            capacity,
            processorLimit);

        await Assert.That(stripeCount).IsEqualTo(expected);
        await Assert.That(capacity / stripeCount).IsGreaterThanOrEqualTo(8);
    }

    [Test]
    [Arguments(20)]
    [Arguments(24)]
    public async Task InitialThreadOrdinalsUseEveryStripeBeforeRepeating(int stripeCount)
    {
        var store = new StripedObjectStore<StoreItem>(stripeCount * 16, stripeCount);
        int[] distribution = new int[stripeCount];
        bool matchesModulo = true;

        for (uint threadOrdinal = 0; threadOrdinal < 65_536; threadOrdinal++)
        {
            int stripeIndex = store.GetAffinityIndex(threadOrdinal);
            matchesModulo &= stripeIndex == (int)(threadOrdinal % (uint)stripeCount);

            if (threadOrdinal < stripeCount)
            {
                distribution[stripeIndex]++;
            }
        }

        matchesModulo &= store.GetAffinityIndex(uint.MaxValue)
            == (int)(uint.MaxValue % (uint)stripeCount);

        await Assert.That(matchesModulo).IsTrue();
        await Assert.That(distribution).IsEquivalentTo(Enumerable.Repeat(1, stripeCount));
    }

    [Test]
    [Arguments(65, 4)]
    [Arguments(320, 20)]
    public async Task PushPopPreservesItemsAcrossFullAndEmptyTransitions(
        int capacity,
        int processorLimit)
    {
        var store = new StripedObjectStore<StoreItem>(capacity, processorLimit);
        StoreItem[] expected = Enumerable.Range(0, capacity)
            .Select(static id => new StoreItem(id))
            .ToArray();

        foreach (StoreItem item in expected)
        {
            await Assert.That(store.TryPush(item)).IsTrue();
        }

        await Assert.That(store.TryPush(new StoreItem(-1))).IsFalse();

        var actual = new HashSet<StoreItem>();
        while (store.TryPop(out StoreItem? item))
        {
            await Assert.That(item).IsNotNull();
            actual.Add(item!);
        }

        await Assert.That(actual).IsEquivalentTo(expected);
        await Assert.That(store.TryPop(out StoreItem? emptyItem)).IsFalse();
        await Assert.That(emptyItem).IsNull();
    }

    [Test]
    [Arguments(8)]
    [Arguments(9)]
    [Arguments(65)]
    [Arguments(72)]
    [Arguments(100)]
    public async Task RingKeepsExactCapacityAcrossWrappedTransitions(int capacity)
    {
        // One stripe: the direct item plus a ring that is exactly a power of two (65) or
        // rounded up past the capacity (72, 100), so the capacity check and cell sequences
        // both have to hold as positions wrap the ring many times at shifting offsets.
        var store = new StripedObjectStore<StoreItem>(capacity, processorLimit: 1);
        StoreItem[] expected = Enumerable.Range(0, capacity)
            .Select(static id => new StoreItem(id))
            .ToArray();
        var overflow = new StoreItem(-1);
        var failures = new List<string>();

        for (int round = 0; round < 64; round++)
        {
            for (int shift = 0; shift < round % 7; shift++)
            {
                if (!store.TryPush(expected[0]) || !store.TryPop(out _))
                {
                    failures.Add($"Round {round} could not shift the ring offset.");
                }
            }

            foreach (StoreItem item in expected)
            {
                if (!store.TryPush(item))
                {
                    failures.Add($"Round {round} rejected item {item.Id} below capacity.");
                }
            }

            if (store.TryPush(overflow))
            {
                failures.Add($"Round {round} accepted an item past capacity.");
            }

            var drained = new HashSet<StoreItem>();
            while (store.TryPop(out StoreItem? item))
            {
                if (!drained.Add(item!))
                {
                    failures.Add($"Round {round} popped item {item!.Id} twice.");
                }
            }

            if (!drained.SetEquals(expected))
            {
                failures.Add($"Round {round} drained {drained.Count} of {capacity} items.");
            }
        }

        await Assert.That(failures).IsEmpty();
    }

    [Test]
    [ParallelLimiter<ConcurrentWorkerLimit>]
    public async Task ConcurrentPushPopStressPreservesOwnershipAcrossFullAndEmptyTransitions()
    {
        const int WorkerCount = 8;
        const int ItemsPerWorker = 8;
        const int Capacity = WorkerCount * ItemsPerWorker;
#if NET8_0
        const int Iterations = 250;
#else
        const int Iterations = 1_000;
#endif
        var store = new StripedObjectStore<StoreItem>(Capacity);
        var failures = new ConcurrentQueue<string>();
        using var start = new Barrier(WorkerCount + 1);
        using var phase = new Barrier(WorkerCount + 1);
        var finalItems = new StoreItem[Capacity];
        StoreItem[] initialItems = Enumerable.Range(0, Capacity)
            .Select(static id => new StoreItem(id))
            .ToArray();

        IEnumerable<Action<CancellationToken>> workers = Enumerable.Range(0, WorkerCount)
            .Select<int, Action<CancellationToken>>(workerIndex => token => RunTransitionStress(
                store,
                initialItems,
                finalItems,
                failures,
                start,
                phase,
                workerIndex,
                ItemsPerWorker,
                Iterations,
                token));

        await ConcurrentTestWorkers.RunAsync(workers.Append(token =>
        {
            ConcurrentTestWorkers.Checkpoint();
            start.SignalAndWait(token);
            var overflow = new StoreItem(-1);

            for (int iteration = 0; iteration < Iterations; iteration++)
            {
                ConcurrentTestWorkers.Checkpoint();
                phase.SignalAndWait(token);
                if (store.TryPush(overflow))
                {
                    failures.Enqueue($"Store accepted an item past Capacity in iteration {iteration}.");
                    if (store.TryPop(out StoreItem? recovered))
                    {
                        overflow = recovered!;
                    }
                }

                ConcurrentTestWorkers.Checkpoint();
                phase.SignalAndWait(token);
                ConcurrentTestWorkers.Checkpoint();
                phase.SignalAndWait(token);
                if (store.TryPop(out StoreItem? unexpected))
                {
                    failures.Enqueue($"Store retained an extra item after draining in iteration {iteration}.");
                    overflow = unexpected!;
                }

                ConcurrentTestWorkers.Checkpoint();
                phase.SignalAndWait(token);
            }
        }));

        await Assert.That(failures).IsEmpty();
        await Assert.That(finalItems.ToHashSet().Count).IsEqualTo(Capacity);
        await Assert.That(finalItems).IsEquivalentTo(initialItems);
    }

    [Test]
    public async Task FreeRunningProducersAndConsumersOnOneStripeKeepOwnershipAndCapacity()
    {
        // One stripe shared by every worker, with more items than room: producers and consumers
        // race on the same head and tail without phase barriers, so each end's cached copy of
        // the other index is routinely stale when it is checked.
        const int WorkerCount = 4;
        const int ItemsPerWorker = 6;
        // The direct slot plus a six-item ring rounded up to eight cells: an overstated head
        // would let the ring take items past the capacity instead of blocking on a cell.
        const int Capacity = 7;
        const int TotalItems = WorkerCount * ItemsPerWorker;
#if NET8_0
        const int Iterations = 20_000;
#else
        const int Iterations = 100_000;
#endif
        var store = new StripedObjectStore<StoreItem>(Capacity, processorLimit: 1);
        var failures = new ConcurrentQueue<string>();
        var held = new List<StoreItem>[WorkerCount];
        for (int worker = 0; worker < WorkerCount; worker++)
        {
            held[worker] = Enumerable.Range(worker * ItemsPerWorker, ItemsPerWorker)
                .Select(static id => new StoreItem(id))
                .ToList();
        }

        IEnumerable<Action<CancellationToken>> workers = Enumerable.Range(0, WorkerCount)
            .Select<int, Action<CancellationToken>>(worker => token =>
            {
                List<StoreItem> items = held[worker];
                for (int iteration = 0; iteration < Iterations; iteration++)
                {
                    token.ThrowIfCancellationRequested();
                    if (items.Count > 0)
                    {
                        StoreItem item = items[^1];
                        if (Interlocked.Exchange(ref item.InStore, 1) != 0)
                        {
                            failures.Enqueue($"Item {item.Id} was pushed while already stored.");
                        }

                        if (store.TryPush(item))
                        {
                            items.RemoveAt(items.Count - 1);
                        }
                        else
                        {
                            Volatile.Write(ref item.InStore, 0);
                        }
                    }

                    // Consumers pop less often than producers push, so the stripe keeps hitting
                    // full as well as empty.
                    if ((iteration & 3) != 0 && store.TryPop(out StoreItem? popped))
                    {
                        if (Interlocked.Exchange(ref popped!.InStore, 0) != 1)
                        {
                            failures.Enqueue($"Item {popped.Id} was popped without being stored.");
                        }

                        items.Add(popped);
                    }
                }
            });

        await ConcurrentTestWorkers.RunAsync(workers);

        var drained = new List<StoreItem>();
        while (store.TryPop(out StoreItem? item))
        {
            drained.Add(item!);
        }

        List<StoreItem> all = [.. held.SelectMany(static items => items), .. drained];
        await Assert.That(failures).IsEmpty();
        await Assert.That(drained.Count).IsLessThanOrEqualTo(Capacity);
        await Assert.That(all.Select(static item => item.Id).Distinct().Count()).IsEqualTo(TotalItems);
        await Assert.That(all.Count).IsEqualTo(TotalItems);
    }

    private static void RunTransitionStress(
        StripedObjectStore<StoreItem> store,
        StoreItem[] initialItems,
        StoreItem[] finalItems,
        ConcurrentQueue<string> failures,
        Barrier start,
        Barrier phase,
        int workerIndex,
        int itemsPerWorker,
        int iterations,
        CancellationToken token)
    {
        var heldItems = new StoreItem[itemsPerWorker];
        Array.Copy(
            initialItems,
            workerIndex * itemsPerWorker,
            heldItems,
            0,
            itemsPerWorker);
        ConcurrentTestWorkers.Checkpoint();
        start.SignalAndWait(token);

        for (int iteration = 0; iteration < iterations; iteration++)
        {
            foreach (StoreItem item in heldItems)
            {
                if (Interlocked.Exchange(ref item.InStore, 1) != 0)
                {
                    failures.Enqueue($"Item {item.Id} was pushed without exclusive ownership.");
                }

                while (!store.TryPush(item))
                {
                    ConcurrentTestWorkers.Checkpoint();
                    token.ThrowIfCancellationRequested();
                    Thread.Yield();
                }
            }

            ConcurrentTestWorkers.Checkpoint();
            phase.SignalAndWait(token);
            ConcurrentTestWorkers.Checkpoint();
            phase.SignalAndWait(token);

            for (int i = 0; i < heldItems.Length; i++)
            {
                StoreItem? item;
                while (!store.TryPop(out item))
                {
                    ConcurrentTestWorkers.Checkpoint();
                    token.ThrowIfCancellationRequested();
                    Thread.Yield();
                }

                if (Interlocked.Exchange(ref item!.InStore, 0) != 1)
                {
                    failures.Enqueue($"Item {item.Id} was popped without exclusive storage ownership.");
                }

                heldItems[i] = item;
            }

            ConcurrentTestWorkers.Checkpoint();
            phase.SignalAndWait(token);
            ConcurrentTestWorkers.Checkpoint();
            phase.SignalAndWait(token);
        }

        Array.Copy(
            heldItems,
            0,
            finalItems,
            workerIndex * itemsPerWorker,
            itemsPerWorker);
    }

    private sealed class StoreItem(int id)
    {
        internal int Id
        {
            get;
        } = id;
        internal int InStore;
    }
}
