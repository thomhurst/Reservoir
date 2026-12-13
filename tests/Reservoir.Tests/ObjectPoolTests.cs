using System.Collections.Concurrent;

namespace Reservoir.Tests;

public class ObjectPoolTests
{
    [Test]
    public async Task RentCreatesWhenPoolIsEmpty()
    {
        var policy = new CountingPolicy();
        var pool = new ObjectPool<PooledItem, CountingPolicy>(policy, maxCapacity: 4);

        PooledItem item = pool.Rent();

        await Assert.That(item.Id).IsEqualTo(1);
    }

    [Test]
    public async Task ReturnThenRentYieldsSameInstance()
    {
        var pool = new ObjectPool<PooledItem, CountingPolicy>(maxCapacity: 4);
        PooledItem expected = pool.Rent();

        pool.Return(expected);
        PooledItem actual = pool.Rent();

        await Assert.That(actual).IsSameReferenceAs(expected);
        await Assert.That(actual.ResetCount).IsEqualTo(1);
    }

    [Test]
    public async Task DefaultPoolRetainsNoMoreThanConfiguredCapacity()
    {
        var policy = new CountingPolicy();
        var pool = new ObjectPool<PooledItem, CountingPolicy>(
            policy,
            maxCapacity: 2);
        PooledItem first = pool.Rent();
        PooledItem second = pool.Rent();
        PooledItem excess = pool.Rent();

        pool.Return(first);
        pool.Return(second);
        pool.Return(excess);

        PooledItem[] rented = new[] { pool.Rent(), pool.Rent(), pool.Rent() };

        await Assert.That(rented).Contains(first);
        await Assert.That(rented).Contains(second);
        await Assert.That(rented).DoesNotContain(excess);
        await Assert.That(policy.Created).IsEqualTo(4);
    }

    [Test]
    [Arguments(64)]
    [Arguments(65)]
    [Arguments(257)]
    public async Task PoolRetainsConfiguredCapacityAcrossStorageBackends(int capacity)
    {
        var policy = new CountingPolicy();
        var pool = new ObjectPool<PooledItem, CountingPolicy>(
            policy,
            capacity);
        var items = new PooledItem[capacity + 1];

        for (int i = 0; i < items.Length; i++)
        {
            items[i] = pool.Rent();
        }

        foreach (PooledItem item in items)
        {
            pool.Return(item);
        }

        var retained = new HashSet<PooledItem>();
        for (int i = 0; i < capacity; i++)
        {
            retained.Add(pool.Rent());
        }

        await Assert.That(retained.Count).IsEqualTo(capacity);
        await Assert.That(retained).DoesNotContain(items[^1]);
        await Assert.That(policy.Created).IsEqualTo(capacity + 1);
    }

    [Test]
    public async Task ResetFalseDiscardsInstance()
    {
        var policy = new CountingPolicy { DiscardReturned = true };
        var pool = new ObjectPool<PooledItem, CountingPolicy>(policy, maxCapacity: 1);
        PooledItem discarded = pool.Rent();

        pool.Return(discarded);
        PooledItem replacement = pool.Rent();

        await Assert.That(replacement).IsNotSameReferenceAs(discarded);
        await Assert.That(discarded.ResetCount).IsEqualTo(1);
    }

    [Test]
    public async Task FactoryConveniencePoolReusesInstances()
    {
        int created = 0;
        var pool = new ObjectPool<PooledItem>(() => new PooledItem(++created), maxCapacity: 1);
        PooledItem expected = pool.Rent();

        pool.Return(expected);

        await Assert.That(pool.Rent()).IsSameReferenceAs(expected);
        await Assert.That(created).IsEqualTo(1);
    }

    [Test]
    public async Task PolicyConveniencePoolUsesPolicyReset()
    {
        var policy = new ReferencePolicy();
        var pool = new ObjectPool<PooledItem>(policy, maxCapacity: 1);
        PooledItem item = pool.Rent();

        pool.Return(item);

        await Assert.That(item.ResetCount).IsEqualTo(1);
    }

    [Test]
    public async Task PolicyAndFactoryConstructorsUseDefaultCapacityAsync()
    {
        using var policyPool = new ObjectPool<PooledItem>(new CountingPolicy());
        using var factoryPool = new ObjectPool<PooledItem>(() => new PooledItem(1));
        int expected = ObjectPool<PooledItem>.DefaultMaximumRetained;

        await Assert.That(expected).IsEqualTo(ObjectPool<PooledItem, CountingPolicy>.DefaultMaximumRetained);
        await Assert.That(policyPool.MaximumRetained).IsEqualTo(expected);
        await Assert.That(factoryPool.MaximumRetained).IsEqualTo(expected);
    }

    [Test]
    public async Task PolicyOnlyConstructorPreservesPolicyAndUsesDefaultCapacityAsync()
    {
        var policy = new CountingPolicy { DiscardReturned = true };
        using var pool = new ObjectPool<PooledItem, CountingPolicy>(policy);

        await Assert.That(pool.MaximumRetained).IsEqualTo(Math.Max(32, 2 * Environment.ProcessorCount));

        PooledItem discarded = pool.Rent();
        pool.Return(discarded);

        await Assert.That(discarded.ResetCount).IsEqualTo(1);

        PooledItem replacement = pool.Rent();

        try
        {
            await Assert.That(replacement).IsNotSameReferenceAs(discarded);
        }
        finally
        {
            pool.Return(replacement);
        }
    }

    [Test]
    public async Task DefaultCapacityFollowsProcessorSizingRule()
    {
        int expected = Math.Max(32, 2 * Environment.ProcessorCount);

        await Assert.That(ObjectPool<PooledItem, CountingPolicy>.DefaultMaximumRetained)
            .IsEqualTo(expected);
        await Assert.That(new ObjectPool<PooledItem, CountingPolicy>().MaximumRetained)
            .IsEqualTo(expected);
    }

    [Test]
    [Arguments(1)]
    [Arguments(8)]
    [Arguments(31)]
    [Arguments(32)]
    [Arguments(40)]
    [Arguments(63)]
    [Arguments(64)]
    public async Task AffinityIndexIsBoundedAndWellDistributed(int capacity)
    {
        const int StripeCount = 65_536;
        var pool = new ObjectPool<PooledItem, CountingPolicy>(capacity);
        int[] distribution = new int[capacity];

        for (uint stripe = 0; stripe < StripeCount; stripe++)
        {
            int index = pool.GetAffinityIndex(stripe);
            await Assert.That(index >= 0 && index < capacity).IsTrue();
            distribution[index]++;
        }

        await Assert.That(distribution).DoesNotContain(0);
        await Assert.That(distribution.Max() - distribution.Min()).IsLessThanOrEqualTo(3);
    }

    [Test]
    public async Task NonPositiveCapacityThrows()
    {
        await Assert.That(() => new ObjectPool<PooledItem, CountingPolicy>(0))
            .Throws<ArgumentOutOfRangeException>();
    }

    [Test]
    public async Task ConcurrentRentAndReturnNeverHandsOutOneInstanceTwice()
    {
        const int WorkerCount = 16;
        const int Iterations = 20_000;
        var pool = new ObjectPool<PooledItem, CountingPolicy>(maxCapacity: WorkerCount);
        var failures = new ConcurrentQueue<string>();
        PooledItem warmItem = pool.Rent();
        pool.Return(warmItem);

        await Task.WhenAll(Enumerable.Range(0, WorkerCount).Select(_ => Task.Run(() =>
        {
            for (int iteration = 0; iteration < Iterations; iteration++)
            {
                PooledItem item = pool.Rent();
                if (Interlocked.Exchange(ref item.InUse, 1) != 0)
                {
                    failures.Enqueue($"Item {item.Id} was rented concurrently.");
                }

                Thread.SpinWait(4);
                Volatile.Write(ref item.InUse, 0);
                pool.Return(item);
            }
        })));

        await Assert.That(failures).IsEmpty();
    }

    [Test]
    [ParallelLimiter<ConcurrentWorkerLimit>]
    [Arguments(1)]
    [Arguments(32)]
    [Arguments(64)]
    [Arguments(65)]
    [Arguments(4096)]
    public async Task RentReturnClearDisposeRacesPreserveExclusiveOwnership(int capacity)
    {
        const int WorkerCount = 8;
#if NET8_0
        const int ClearCount = 500;
#else
        const int ClearCount = 2_000;
#endif
        var state = new StressState();
        var pool = new ObjectPool<StressItem, StressPolicy>(
            new StressPolicy(state),
            capacity);
        using var start = new Barrier(WorkerCount + 2);

        IEnumerable<Action<CancellationToken>> workers = Enumerable.Range(0, WorkerCount)
            .Select<int, Action<CancellationToken>>(workerIndex => token =>
                StressPoolUntilDisposed(pool, state, start, workerIndex, token));
        Action<CancellationToken> clearer = token =>
        {
            ConcurrentTestWorkers.Checkpoint();
            start.SignalAndWait(token);
            for (int i = 0; i < ClearCount; i++)
            {
                ConcurrentTestWorkers.Checkpoint();
                token.ThrowIfCancellationRequested();
                pool.Clear();
                Thread.SpinWait(16);
            }

            // On a loaded runner the clear loop can finish before any worker is scheduled
            // for a complete rent/return, and disposing then ends the test with zero resets.
            // The pool is still usable here and workers cannot exit before Stopping is set,
            // so at least one return — and its reset — must eventually land.
            // Yield to renters if the first reset is slow on an oversubscribed runner.
            var spinner = new SpinWait();

            while (Volatile.Read(ref state.ResetCount) == 0)
            {
                ConcurrentTestWorkers.Checkpoint();
                token.ThrowIfCancellationRequested();
                spinner.SpinOnce();
            }

            pool.Dispose();
            Volatile.Write(ref state.Stopping, 1);
        };

        await ConcurrentTestWorkers.RunAsync(
            workers.Append(clearer).Append(token => start.SignalAndWait(token)));

        await Assert.That(state.Failures).IsEmpty();
        await Assert.That(state.ResetCount > 0).IsTrue();
        await Assert.That(() => pool.Rent()).Throws<ObjectDisposedException>();
    }

    [Test]
    // Keep forced collections in other tests outside the allocation measurement.
    [NotInParallel]
    [Arguments(32)]
    [Arguments(65)]
    [Arguments(4096)]
    public async Task WarmRentAndReturnAllocatesNothing(int capacity)
    {
        const int Iterations = 10_000;
        var pool = new ObjectPool<PooledItem, CountingPolicy>(maxCapacity: capacity);
        PooledItem warm = pool.Rent();
        pool.Return(warm);

        // The first rent creates an item. Exercise reuse too so Mutato records coverage
        // for the successful rent before we measure allocations.
        pool.Return(pool.Rent());

        long before = GC.GetAllocatedBytesForCurrentThread();

        for (int i = 0; i < Iterations; i++)
        {
            PooledItem item = pool.Rent();
            pool.Return(item);
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        await Assert.That(allocated).IsEqualTo(0);
    }

    [Test]
    [ParallelLimiter<ConcurrentWorkerLimit>]
    public async Task RentReturnStressPreservesOwnershipAndStateAcrossWorkerCounts()
    {
        const int Capacity = 32;
#if NET8_0
        const int Iterations = 25_000;
#else
        const int Iterations = 100_000;
#endif
        int[] workerCounts = [1, 4, 8, 16, 32];
        var state = new StressState();
        var pool = new ObjectPool<StressItem, StressPolicy>(
            new StressPolicy(state),
            Capacity);
        var initialItems = new StressItem[Capacity];

        for (int i = 0; i < initialItems.Length; i++)
        {
            initialItems[i] = pool.Rent();
        }

        foreach (StressItem item in initialItems)
        {
            pool.Return(item);
        }

        foreach (int workerCount in workerCounts)
        {
            using var start = new Barrier(workerCount + 1);
            IEnumerable<Action<CancellationToken>> workers = Enumerable.Range(0, workerCount)
                .Select<int, Action<CancellationToken>>(workerIndex => token =>
                    StressPool(pool, state, start, workerIndex, Iterations, token));

            await ConcurrentTestWorkers.RunAsync(
                workers.Append(token => start.SignalAndWait(token)));
        }

        // A contended rent can miss a moving item. Once workers stop, draining must create nothing.
        int createdBeforeDrain = state.CreatedCount;
        var retainedItems = new HashSet<StressItem>();
        for (int i = 0; i < Capacity; i++)
        {
            retainedItems.Add(pool.Rent());
        }

        int expectedResetCount = Capacity + (workerCounts.Sum() * Iterations);

        await Assert.That(state.Failures).IsEmpty();
        await Assert.That(createdBeforeDrain - state.DestroyedCount).IsEqualTo(Capacity);
        await Assert.That(state.CreatedCount).IsEqualTo(createdBeforeDrain);
        await Assert.That(state.ResetCount).IsEqualTo(expectedResetCount);
        await Assert.That(retainedItems.Count).IsEqualTo(Capacity);
    }

    [Test]
    [ParallelLimiter<ConcurrentWorkerLimit>]
    public async Task LargePoolPreservesOwnershipUnderContention()
    {
        const int Capacity = 256;
        const int WorkerCount = 16;
        const int Iterations = 20_000;
        var state = new StressState();
        var pool = new ObjectPool<StressItem, StressPolicy>(
            new StressPolicy(state),
            Capacity);
        var initialItems = new StressItem[Capacity];

        for (int i = 0; i < initialItems.Length; i++)
        {
            initialItems[i] = pool.Rent();
        }

        foreach (StressItem item in initialItems)
        {
            pool.Return(item);
        }

        using var start = new Barrier(WorkerCount + 1);
        IEnumerable<Action<CancellationToken>> workers = Enumerable.Range(0, WorkerCount)
            .Select<int, Action<CancellationToken>>(workerIndex => token =>
                StressPool(pool, state, start, workerIndex, Iterations, token));

        await ConcurrentTestWorkers.RunAsync(
            workers.Append(token => start.SignalAndWait(token)));

        var retainedItems = new HashSet<StressItem>();
        for (int i = 0; i < Capacity; i++)
        {
            retainedItems.Add(pool.Rent());
        }

        await Assert.That(state.Failures).IsEmpty();
        await Assert.That(state.CreatedCount).IsEqualTo(Capacity);
        await Assert.That(retainedItems.Count).IsEqualTo(Capacity);
    }

    [Test]
    [ParallelLimiter<ConcurrentWorkerLimit>]
    public async Task LargePoolReusesInstanceAcrossThreadHandoffs()
    {
        const int Iterations = 20_000;
        var pool = new ObjectPool<PooledItem, CountingPolicy>(
            default,
            maxCapacity: 65);
        PooledItem expected = pool.Rent();
        pool.Return(expected);
        using var rented = new SemaphoreSlim(0, 1);
        using var returned = new SemaphoreSlim(0, 1);
        PooledItem? handoff = null;

        Action<CancellationToken> producer = token =>
        {
            for (int i = 0; i < Iterations; i++)
            {
                ConcurrentTestWorkers.Checkpoint();
                token.ThrowIfCancellationRequested();
                handoff = pool.Rent();
                rented.Release();
                ConcurrentTestWorkers.Checkpoint();
                if (!returned.Wait(TimeSpan.FromSeconds(10), token))
                {
                    throw new TimeoutException("Return thread did not complete the handoff.");
                }
            }
        };

        Action<CancellationToken> consumer = token =>
        {
            for (int i = 0; i < Iterations; i++)
            {
                token.ThrowIfCancellationRequested();
                ConcurrentTestWorkers.Checkpoint();
                if (!rented.Wait(TimeSpan.FromSeconds(10), token))
                {
                    throw new TimeoutException("Rent thread did not complete the handoff.");
                }

                pool.Return(handoff!);
                returned.Release();
            }
        };

        await ConcurrentTestWorkers.RunAsync([producer, consumer]);

        await Assert.That(pool.Rent()).IsSameReferenceAs(expected);
        await Assert.That(expected.ResetCount).IsEqualTo(Iterations + 1);
    }

    [Test]
    [ParallelLimiter<ConcurrentWorkerLimit>]
    [Arguments(1)]
    [Arguments(2)]
    public async Task SmallPoolReusesInstancesAcrossThreadHandoffs(int inFlight)
    {
        const int Iterations = 20_000;
        var policy = new CountingPolicy();
        var pool = new ObjectPool<PooledItem, CountingPolicy>(
            policy,
            maxCapacity: 32);
        using var rented = new SemaphoreSlim(0, 1);
        using var returned = new SemaphoreSlim(0, 1);
        var handoff = new PooledItem[inFlight];

        // The renting thread never returns and the returning thread never rents, so every rent
        // misses the renter's home slot and, with two objects in flight, every second return
        // displaces past the returner's home slot: the shared tier's scan paths carry the whole
        // exchange, and they must keep finding the same objects instead of creating new ones.
        Action<CancellationToken> producer = token =>
        {
            for (int i = 0; i < Iterations; i++)
            {
                ConcurrentTestWorkers.Checkpoint();
                token.ThrowIfCancellationRequested();
                for (int j = 0; j < handoff.Length; j++)
                {
                    PooledItem item = pool.Rent();
                    if (Interlocked.Exchange(ref item.InUse, 1) != 0)
                    {
                        throw new InvalidOperationException(
                            $"Item {item.Id} was rented while already in use.");
                    }

                    handoff[j] = item;
                }

                rented.Release();
                ConcurrentTestWorkers.Checkpoint();
                if (!returned.Wait(TimeSpan.FromSeconds(10), token))
                {
                    throw new TimeoutException("Return thread did not complete the handoff.");
                }
            }
        };

        Action<CancellationToken> consumer = token =>
        {
            for (int i = 0; i < Iterations; i++)
            {
                token.ThrowIfCancellationRequested();
                ConcurrentTestWorkers.Checkpoint();
                if (!rented.Wait(TimeSpan.FromSeconds(10), token))
                {
                    throw new TimeoutException("Rent thread did not complete the handoff.");
                }

                foreach (PooledItem item in handoff)
                {
                    Volatile.Write(ref item.InUse, 0);
                    pool.Return(item);
                }

                returned.Release();
            }
        };

        await ConcurrentTestWorkers.RunAsync([producer, consumer]);

        await Assert.That(policy.Created).IsEqualTo(inFlight);
    }

    private static void StressPool(
        ObjectPool<StressItem, StressPolicy> pool,
        StressState state,
        Barrier start,
        int workerIndex,
        int iterations,
        CancellationToken token)
    {
        ConcurrentTestWorkers.Checkpoint();
        start.SignalAndWait(token);

        for (int iteration = 0; iteration < iterations; iteration++)
        {
            ConcurrentTestWorkers.Checkpoint();
            token.ThrowIfCancellationRequested();
            StressItem item = pool.Rent();
            if (Interlocked.Exchange(ref item.InUse, 1) != 0)
            {
                state.RecordFailure($"Item {item.Id} was rented concurrently.");
            }

            if (item.Value != 0 || item.ValueComplement != 0)
            {
                state.RecordFailure($"Item {item.Id} was rented with stale or torn state.");
            }

            long value = ((long)workerIndex << 32) | (uint)(iteration + 1);
            item.Value = value;
            item.ValueComplement = ~value;
            Volatile.Write(ref item.InUse, 0);
            pool.Return(item);
        }
    }

    private static void StressPoolUntilDisposed(
        ObjectPool<StressItem, StressPolicy> pool,
        StressState state,
        Barrier start,
        int workerIndex,
        CancellationToken token)
    {
        ConcurrentTestWorkers.Checkpoint();
        start.SignalAndWait(token);
        int iteration = 0;

        while (Volatile.Read(ref state.Stopping) == 0)
        {
            ConcurrentTestWorkers.Checkpoint();
            token.ThrowIfCancellationRequested();
            StressItem item;
            try
            {
                item = pool.Rent();
            }
            catch (ObjectDisposedException)
            {
                return;
            }

            if (Interlocked.Exchange(ref item.InUse, 1) != 0)
            {
                state.RecordFailure($"Item {item.Id} was rented concurrently.");
            }

            long value = ((long)workerIndex << 32) | (uint)++iteration;
            item.Value = value;
            item.ValueComplement = ~value;
            Thread.SpinWait(4);
            Volatile.Write(ref item.InUse, 0);
            pool.Return(item);
        }
    }

    private sealed class PooledItem(int id)
    {
        internal int Id
        {
            get;
        } = id;
        internal int InUse;
        internal int ResetCount;
    }

    private sealed class StressItem(int id)
    {
        internal int Id
        {
            get;
        } = id;
        internal int InUse;
        internal long Value;
        internal long ValueComplement;
    }

    private sealed class StressState
    {
        private const int MaximumRecordedFailures = 100;
        private int _failureCount;

        internal ConcurrentQueue<string> Failures
        {
            get;
        } = new();
        internal int CreatedCount;
        internal int DestroyedCount;
        internal int ResetCount;
        internal int Stopping;

        internal void RecordFailure(string message)
        {
            if (Interlocked.Increment(ref _failureCount) <= MaximumRecordedFailures)
            {
                Failures.Enqueue(message);
            }
        }
    }

    private readonly struct StressPolicy(StressState state) : IPooledObjectPolicy<StressItem>
    {
        public void Destroy(StressItem obj)
        {
            Interlocked.Increment(ref state.DestroyedCount);
        }

        public StressItem Create()
        {
            return new(Interlocked.Increment(ref state.CreatedCount));
        }

        public bool TryReset(StressItem obj)
        {
            if ((obj.Value != 0 || obj.ValueComplement != 0)
                && obj.ValueComplement != ~obj.Value)
            {
                state.RecordFailure($"Item {obj.Id} contained torn state during reset.");
            }

            obj.Value = 0;
            obj.ValueComplement = 0;
            Interlocked.Increment(ref state.ResetCount);
            return true;
        }
    }

    private struct CountingPolicy : IPooledObjectPolicy<PooledItem>
    {
        private Counter? _counter = new();

        public CountingPolicy()
        {
        }

        public void Destroy(PooledItem obj)
        {
        }

        internal bool DiscardReturned
        {
            get; init;
        }
        internal int Created => _counter?.Value ?? 0;

        public PooledItem Create()
        {
            Counter counter = _counter ??= new Counter();
            return new PooledItem(Interlocked.Increment(ref counter.Value));
        }

        public bool TryReset(PooledItem obj)
        {
            Interlocked.Increment(ref obj.ResetCount);
            return !DiscardReturned;
        }

        private sealed class Counter
        {
            internal int Value;
        }
    }

    private sealed class ReferencePolicy : IPooledObjectPolicy<PooledItem>
    {
        private int _created;

        public void Destroy(PooledItem obj)
        {
        }

        public PooledItem Create()
        {
            return new(Interlocked.Increment(ref _created));
        }

        public bool TryReset(PooledItem obj)
        {
            Interlocked.Increment(ref obj.ResetCount);
            return true;
        }
    }
}
