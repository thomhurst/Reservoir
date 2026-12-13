using System.Runtime.CompilerServices;

namespace Reservoir.Tests;

public class RetainedItemCollectionTests
{
    private static readonly AsyncLocal<object?> s_callbackState = new();

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task IdleListReleasesElements(bool scoped)
    {
        var pool = new ListPool<object>(maxRetainedCapacity: 64, maxCapacity: 1);

        await CheckIdleCollectionAsync<List<object>>(pool.Rent, pool.Return, use =>
        {
            using ListPool<object>.Lease lease = pool.RentScoped(out List<object> collection);
            use(collection);
        }, collection => collection.Count, scoped, (collection, first, second) =>
        {
            collection.Add(first);
            collection.Add(second);
        });
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task IdleQueueReleasesElements(bool scoped)
    {
        var pool = new QueuePool<object>(maxRetainedCapacity: 64, maxCapacity: 1);

        await CheckIdleCollectionAsync<Queue<object>>(pool.Rent, pool.Return, use =>
        {
            using QueuePool<object>.Lease lease = pool.RentScoped(out Queue<object> collection);
            use(collection);
        }, collection => collection.Count, scoped, (collection, first, second) =>
        {
            collection.Enqueue(first);
            collection.Enqueue(second);
        });
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task IdleStackReleasesElements(bool scoped)
    {
        var pool = new StackPool<object>(maxRetainedCapacity: 64, maxCapacity: 1);

        await CheckIdleCollectionAsync<Stack<object>>(pool.Rent, pool.Return, use =>
        {
            using StackPool<object>.Lease lease = pool.RentScoped(out Stack<object> collection);
            use(collection);
        }, collection => collection.Count, scoped, (collection, first, second) =>
        {
            collection.Push(first);
            collection.Push(second);
        });
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task IdleHashSetReleasesElements(bool scoped)
    {
        var pool = new HashSetPool<object>(maxRetainedCapacity: 64, maxCapacity: 1);

        await CheckIdleCollectionAsync<HashSet<object>>(pool.Rent, pool.Return, use =>
        {
            using HashSetPool<object>.Lease lease = pool.RentScoped(out HashSet<object> collection);
            use(collection);
        }, collection => collection.Count, scoped, (collection, first, second) =>
        {
            collection.Add(first);
            collection.Add(second);
        });
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task IdleDictionaryReleasesKeysAndValues(bool scoped)
    {
        var pool = new DictionaryPool<object, object>(maxRetainedCapacity: 64, maxCapacity: 1);

        await CheckIdleCollectionAsync<Dictionary<object, object>>(pool.Rent, pool.Return, use =>
        {
            using DictionaryPool<object, object>.Lease lease = pool.RentScoped(out Dictionary<object, object> collection);
            use(collection);
        }, collection => collection.Count, scoped, (collection, key, value) => collection.Add(key, value));
    }

    private static async Task CheckIdleCollectionAsync<T>(
        Func<T> rent,
        Action<T> returnItem,
        Action<Action<T>> useScoped,
        Func<T, int> count,
        bool scoped,
        Action<T, object, object> populate) where T : class
    {
        (WeakReference<T> rental, WeakReference<object> first, WeakReference<object> second) =
            SeedCollection(rent, returnItem, useScoped, scoped, populate);

        bool firstAlive = CollectAndCheck(first);
        bool secondAlive = CollectAndCheck(second);
        GC.KeepAlive(rent.Target);
        await Assert.That(firstAlive).IsFalse();
        await Assert.That(secondAlive).IsFalse();

        T next = rent();

        try
        {
            await Assert.That(rental.TryGetTarget(out T? original)).IsTrue();
            await Assert.That(next).IsSameReferenceAs(original);
            await Assert.That(count(next)).IsEqualTo(0);
        }
        finally
        {
            returnItem(next);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (WeakReference<T>, WeakReference<object>, WeakReference<object>) SeedCollection<T>(
        Func<T> rent,
        Action<T> returnItem,
        Action<Action<T>> useScoped,
        bool scoped,
        Action<T, object, object> populate) where T : class
    {
        object first = new();
        object second = new();
        WeakReference<T>? rental = null;

        void Fill(T collection)
        {
            rental = new WeakReference<T>(collection);
            populate(collection, first, second);
        }

        if (scoped)
        {
            useScoped(Fill);
        }
        else
        {
            T collection = rent();
            Fill(collection);
            returnItem(collection);
        }

        return (rental!, new(first), new(second));
    }

    [Test]
    [Arguments(false, false)]
    [Arguments(false, true)]
    [Arguments(true, false)]
    [Arguments(true, true)]
    public async Task DestroyedItemsAreCollectibleWhilePoolRemainsAlive(bool scoped, bool dispose)
    {
        var state = new State();
        var pool = new ObjectPool<Item, Policy>(new Policy(state), 1);
        WeakReference<Item> item = Seed(pool, scoped);

        if (dispose)
        {
            pool.Dispose();
        }
        else
        {
            pool.Clear();
        }

        bool alive = CollectAndCheck(item);
        GC.KeepAlive(pool);
        await Assert.That(state.Destroyed).IsEqualTo(1);
        await Assert.That(alive).IsFalse();
    }

    [Test]
    [ParallelLimiter<ConcurrentWorkerLimit>]
    [Arguments(1)]
    [Arguments(9)]
    public async Task CapturedItemsAreCollectibleAfterCleanupThrows(int workerCount)
    {
        var state = new State();
        // Capacity covers every worker so each returned item is retained until Clear.
        using var pool = new ObjectPool<Item, Policy>(new Policy(state), workerCount);
        var items = new WeakReference<Item>[workerCount];
        // Every worker holds its rental until all have rented, so each seeds a distinct item.
        using var rented = new Barrier(workerCount);
        await ConcurrentTestWorkers.RunAsync(Enumerable.Range(0, workerCount)
            .Select<int, Action<CancellationToken>>(index => token => items[index] = SeedTogether(pool, rented, token)));

        // Arm the failure only after seeding so Dispose cannot mask a worker timeout.
        state.Failure = new InvalidOperationException("Cleanup failed.");
        await Assert.That(() => pool.Clear()).Throws<InvalidOperationException>();

        bool alive = items.Any(CollectAndCheck);
        GC.KeepAlive(pool);
        await Assert.That(state.Destroyed).IsEqualTo(workerCount);
        await Assert.That(alive).IsFalse();
    }

    [Test]
    public async Task ActiveRegistrationObservesCapturedAsyncLocalValue()
    {
        using var pool = new CancellationTokenSourcePool(1);
        using CancellationTokenSource source = pool.Rent();
        StrongBox<bool> state = RegisterAmbientCallback(source);

        source.Cancel();

        await Assert.That(state.Value).IsTrue();
    }

    [Test]
    [Arguments(false, false)]
    [Arguments(true, false)]
    [Arguments(false, true)]
    [Arguments(true, true)]
    public async Task CallbackStateIsCollectibleWhileSourceRemainsInPool(bool scoped, bool captureAmbient)
    {
        using var pool = new CancellationTokenSourcePool(1);
        (WeakReference<object> state, WeakReference<CancellationTokenSource> rental) =
            SeedIdleSourceWithCallback(pool, scoped, captureAmbient);

        bool alive = CollectAndCheck(state);
        GC.KeepAlive(pool);
        await Assert.That(alive).IsFalse();

        using CancellationTokenSource next = pool.Rent();
        await Assert.That(rental.TryGetTarget(out CancellationTokenSource? original)).IsTrue();
        await Assert.That(next).IsSameReferenceAs(original);
    }

    [Test]
    public async Task UpstreamSourceIsCollectibleWhileLinkedSourceRemainsInPool()
    {
        using var pool = new CancellationTokenSourcePool(1);
        (WeakReference<CancellationTokenSource> upstream, WeakReference<CancellationTokenSource> rental) =
            SeedIdleLinkedSource(pool);

        bool alive = CollectAndCheck(upstream);
        GC.KeepAlive(pool);
        await Assert.That(alive).IsFalse();

        using CancellationTokenSource next = pool.Rent();
        await Assert.That(rental.TryGetTarget(out CancellationTokenSource? original)).IsTrue();
        await Assert.That(next).IsSameReferenceAs(original);
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task DestroyedScopedSourcesAreCollectibleWhilePoolRemainsAlive(bool dispose)
    {
        var pool = new CancellationTokenSourcePool(1);
        WeakReference<CancellationTokenSource> source = Seed(pool);
        if (dispose)
        {
            pool.Dispose();
        }
        else
        {
            pool.Clear();
        }

        bool alive = CollectAndCheck(source);
        GC.KeepAlive(pool);
        await Assert.That(alive).IsFalse();
    }

    [Test]
    public async Task LocallyCanceledLinkedSourceIsCollectibleWhileUpstreamRemainsAlive()
    {
        using var pool = new CancellationTokenSourcePool(1);
        using var upstream = new CancellationTokenSource();
        WeakReference<CancellationTokenSource> source = SeedCanceledLinkedSource(pool, upstream);

        bool alive = CollectAndCheck(source);
        GC.KeepAlive(pool);
        GC.KeepAlive(upstream);

        await Assert.That(alive).IsFalse();
        await Assert.That(upstream.IsCancellationRequested).IsFalse();
    }

    [Test]
    [ParallelLimiter<ConcurrentWorkerLimit>]
    [Arguments(false)]
    [Arguments(true)]
    public async Task ConcurrentRentClearDisposeAndGcPreserveOwnership(bool scoped)
    {
        var state = new RaceState();
        using var pool = new ObjectPool<RaceItem, RacePolicy>(new RacePolicy(state), 4);
        using var start = new Barrier(5);
        using var returned = new ManualResetEventSlim();
        IEnumerable<Action<CancellationToken>> workers = Enumerable.Range(0, 4)
            .Select<int, Action<CancellationToken>>(_ => token =>
            {
                ConcurrentTestWorkers.Checkpoint();
                start.SignalAndWait(token);
                while (true)
                {
                    ConcurrentTestWorkers.Checkpoint();
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        if (scoped)
                        {
                            using PooledLease<RaceItem, RacePolicy> lease = pool.RentScoped();
                            Use(lease.Value, state);
                        }
                        else
                        {
                            RaceItem item = pool.Rent();
                            Use(item, state);
                            pool.Return(item);
                        }

                        returned.Set();
                    }
                    catch (ObjectDisposedException)
                    {
                        return;
                    }
                }
            });

        await ConcurrentTestWorkers.RunAsync(workers.Append(token =>
        {
            ConcurrentTestWorkers.Checkpoint();
            start.SignalAndWait(token);
            for (int i = 0; i < 500; i++)
            {
                ConcurrentTestWorkers.Checkpoint();
                token.ThrowIfCancellationRequested();
                pool.Clear();
                if ((i & 31) == 0)
                {
                    GC.Collect();
                }
            }

            ConcurrentTestWorkers.Checkpoint();
            returned.Wait(token);
            pool.Dispose();
        }));

        await Assert.That(state.Failures).IsEqualTo(0);
        await Assert.That(state.Destroyed).IsEqualTo(state.Created);
    }

    [Test]
    [ParallelLimiter<ConcurrentWorkerLimit>]
    public async Task ConcurrentScopedSourcesClearDisposeAndGcPreserveOwnership()
    {
        using var pool = new CancellationTokenSourcePool(4);
        using var start = new Barrier(5);
        using var returned = new ManualResetEventSlim();
        IEnumerable<Action<CancellationToken>> workers = Enumerable.Range(0, 4)
            .Select<int, Action<CancellationToken>>(_ => token =>
            {
                ConcurrentTestWorkers.Checkpoint();
                start.SignalAndWait(token);
                while (true)
                {
                    ConcurrentTestWorkers.Checkpoint();
                    token.ThrowIfCancellationRequested();
                    CancellationTokenSourcePool.Lease lease;
                    try
                    {
                        lease = pool.RentScoped();
                    }
                    catch (ObjectDisposedException)
                    {
                        return;
                    }

                    using (lease)
                    {
                        // Accessing Token throws if a concurrent clear destroyed this rental.
                        lease.Value.Token.ThrowIfCancellationRequested();
                        Thread.SpinWait(8);
                        lease.Value.Token.ThrowIfCancellationRequested();
                    }

                    returned.Set();
                }
            });

        await ConcurrentTestWorkers.RunAsync(workers.Append(token =>
        {
            ConcurrentTestWorkers.Checkpoint();
            start.SignalAndWait(token);
            for (int i = 0; i < 500; i++)
            {
                ConcurrentTestWorkers.Checkpoint();
                token.ThrowIfCancellationRequested();
                pool.Clear();
                if ((i & 31) == 0)
                {
                    GC.Collect();
                }
            }

            ConcurrentTestWorkers.Checkpoint();
            returned.Wait(token);
            pool.Dispose();
        }));
    }

    private static void Use(RaceItem item, RaceState state)
    {
        if (Interlocked.CompareExchange(ref item.State, 1, 0) != 0)
        {
            Interlocked.Increment(ref state.Failures);
        }

        Thread.SpinWait(8);
        if (Interlocked.Exchange(ref item.State, 0) != 1)
        {
            Interlocked.Increment(ref state.Failures);
        }
    }

    private sealed class RaceItem
    {
        // 0 = available, 1 = rented, 2 = destroyed.
        internal int State;
    }

    private sealed class RaceState
    {
        internal int Created;
        internal int Destroyed;
        internal int Failures;
    }

    private readonly struct RacePolicy(RaceState state) : IPooledObjectDestroyPolicy<RaceItem>
    {
        public RaceItem Create()
        {
            Interlocked.Increment(ref state.Created);
            return new RaceItem();
        }

        public bool TryReset(RaceItem item)
        {
            return true;
        }

        public void Destroy(RaceItem item)
        {
            if (Interlocked.Exchange(ref item.State, 2) != 0)
            {
                Interlocked.Increment(ref state.Failures);
            }

            Interlocked.Increment(ref state.Destroyed);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference<Item> Seed(ObjectPool<Item, Policy> pool, bool scoped)
    {
        if (scoped)
        {
            using PooledLease<Item, Policy> lease = pool.RentScoped();
            return new WeakReference<Item>(lease.Value);
        }

        Item item = pool.Rent();
        pool.Return(item);
        return new WeakReference<Item>(item);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference<Item> SeedTogether(
        ObjectPool<Item, Policy> pool,
        Barrier rented,
        CancellationToken token)
    {
        using PooledLease<Item, Policy> lease = pool.RentScoped();
        ConcurrentTestWorkers.Checkpoint();
        rented.SignalAndWait(token);
        return new WeakReference<Item>(lease.Value);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (WeakReference<object> State, WeakReference<CancellationTokenSource> Rental)
        SeedIdleSourceWithCallback(CancellationTokenSourcePool pool, bool scoped, bool captureAmbient)
    {
        if (scoped)
        {
            using CancellationTokenSourcePool.Lease lease = pool.RentScoped();
            return RegisterCallback(lease.Value);
        }

        using CancellationTokenSource source = pool.Rent();
        return RegisterCallback(source);

        (WeakReference<object>, WeakReference<CancellationTokenSource>) RegisterCallback(CancellationTokenSource rental)
        {
            // Leave both kinds of registration intact so only the pool reset can release the state.
            object state = captureAmbient ? RegisterAmbientCallback(rental) : RegisterExplicitCallback(rental);
            return (new WeakReference<object>(state), new WeakReference<CancellationTokenSource>(rental));
        }

        static object RegisterExplicitCallback(CancellationTokenSource rental)
        {
            object state = new();
            _ = rental.Token.Register(
                static _ =>
                {
                },
                state
            );
            return state;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static StrongBox<bool> RegisterAmbientCallback(CancellationTokenSource rental)
    {
        var state = new StrongBox<bool>(false);
        object? previous = s_callbackState.Value;

        try
        {
            s_callbackState.Value = state;
            _ = rental.Token.Register(static () =>
            {
                if (s_callbackState.Value is StrongBox<bool> captured)
                {
                    captured.Value = true;
                }
            });
        }
        finally
        {
            s_callbackState.Value = previous;
        }

        return state;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (WeakReference<CancellationTokenSource> Upstream, WeakReference<CancellationTokenSource> Rental)
        SeedIdleLinkedSource(CancellationTokenSourcePool pool)
    {
        using var upstream = new CancellationTokenSource();
        using CancellationTokenSource rental = pool.RentLinked(upstream.Token);
        return (new WeakReference<CancellationTokenSource>(upstream), new WeakReference<CancellationTokenSource>(rental));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference<CancellationTokenSource> Seed(CancellationTokenSourcePool pool)
    {
        using CancellationTokenSourcePool.Lease lease = pool.RentScoped();
        return new WeakReference<CancellationTokenSource>(lease.Value);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference<CancellationTokenSource> SeedCanceledLinkedSource(
        CancellationTokenSourcePool pool,
        CancellationTokenSource upstream)
    {
        using CancellationTokenSource source = pool.RentLinked(upstream.Token);
        source.Cancel();
        return new WeakReference<CancellationTokenSource>(source);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool CollectAndCheck<T>(WeakReference<T> reference) where T : class
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        return reference.TryGetTarget(out _);
    }

    private sealed class Item
    {
        internal readonly byte[] Payload = new byte[1024 * 1024];
    }

    private sealed class State
    {
        internal int Destroyed;
        internal Exception? Failure;
    }

    private readonly struct Policy(State state) : IPooledObjectDestroyPolicy<Item>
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
            Interlocked.Increment(ref state.Destroyed);
            if (state.Failure is { } failure)
            {
                throw failure;
            }
        }
    }
}
