using System.Collections.Concurrent;
using System.Text;

namespace Reservoir.Tests;

public class ScopedCollectionPoolTests
{
    [Test]
    public async Task StaleListLeaseCannotReleaseFactoryRentalAsync()
    {
        var listPool = new ListPool<int>(maxRetainedCapacity: 64, maxCapacity: 1);
        var factoryPool = new ObjectPool<List<int>>(static () => new List<int>(), maxCapacity: 1);
        ListPool<int>.Lease first = listPool.RentScoped(out List<int> list);
        list.Add(1);
        ListPool<int>.Lease stale = first;
        first.Dispose();

        PooledLease<List<int>> live = factoryPool.RentScoped(out List<int> factoryList);
        factoryList.Add(2);
        bool staleThrows = false;

        try
        {
            _ = stale.Value;
        }
        catch (ObjectDisposedException)
        {
            staleThrows = true;
        }

        stale.Dispose();
        List<int> current = live.Value;
        int marker = current.Single();
        live.Dispose();

        await AssertListOwnershipAsync(listPool, list, factoryPool, factoryList);
        await Assert.That(staleThrows).IsTrue();
        await Assert.That(current).IsSameReferenceAs(factoryList);
        await Assert.That(marker).IsEqualTo(2);
    }

    [Test]
    public async Task StaleFactoryLeaseCannotReleaseListRentalAsync()
    {
        var listPool = new ListPool<int>(maxRetainedCapacity: 64, maxCapacity: 1);
        var factoryPool = new ObjectPool<List<int>>(static () => new List<int>(), maxCapacity: 1);
        PooledLease<List<int>> first = factoryPool.RentScoped(out List<int> factoryList);
        factoryList.Add(2);
        PooledLease<List<int>> stale = first;
        first.Dispose();

        ListPool<int>.Lease live = listPool.RentScoped(out List<int> list);
        list.Add(1);
        bool staleThrows = false;

        try
        {
            _ = stale.Value;
        }
        catch (ObjectDisposedException)
        {
            staleThrows = true;
        }

        stale.Dispose();
        List<int> current = live.Value;
        int marker = current.Single();
        live.Dispose();

        await AssertListOwnershipAsync(listPool, list, factoryPool, factoryList);
        await Assert.That(staleThrows).IsTrue();
        await Assert.That(current).IsSameReferenceAs(list);
        await Assert.That(marker).IsEqualTo(1);
    }

    private static async Task AssertListOwnershipAsync(ListPool<int> listPool, List<int> list,
        ObjectPool<List<int>> factoryPool, List<int> factoryList)
    {
        List<int> returnedList = listPool.Rent();
        List<int> returnedFactoryList = factoryPool.Rent();

        await Assert.That(returnedList).IsSameReferenceAs(list);
        await Assert.That(returnedList).IsEmpty();
        await Assert.That(returnedFactoryList).IsSameReferenceAs(factoryList);
        await Assert.That(returnedFactoryList.Single()).IsEqualTo(2);
    }

    [Test]
    public async Task DeepScopedCopiesCannotReleaseReplacementOrAnotherPoolsRental()
    {
        var pool = new ListPool<int>();
        var otherPool = new ListPool<int>();
        ListPool<int>.Lease first = pool.RentScoped(out List<int> firstItem);
        ListPool<int>.Lease second = pool.RentScoped(out List<int> secondItem);
        ListPool<int>.Lease third = pool.RentScoped(out List<int> thirdItem);
        ListPool<int>.Lease fourth = pool.RentScoped();
        ListPool<int>.Lease fifth = pool.RentScoped(out List<int> fifthItem);
        ListPool<int>.Lease other = otherPool.RentScoped(out List<int> otherItem);
        ListPool<int>.Lease stalePrimary = first;
        ListPool<int>.Lease staleNested = fourth;

        fourth.Dispose();
        first.Dispose();
        ListPool<int>.Lease primaryReplacement = pool.RentScoped();
        ListPool<int>.Lease nestedReplacement = pool.RentScoped();
        stalePrimary.Dispose();
        staleNested.Dispose();

        bool stalePrimaryThrows = false;
        bool staleNestedThrows = false;
        try
        {
            _ = stalePrimary.Value;
        }
        catch (ObjectDisposedException)
        {
            stalePrimaryThrows = true;
        }

        try
        {
            _ = staleNested.Value;
        }
        catch (ObjectDisposedException)
        {
            staleNestedThrows = true;
        }

        List<int>[] owned = [second.Value, third.Value, fifth.Value, other.Value,
            primaryReplacement.Value, nestedReplacement.Value];
        bool activeValuesPreserved = ReferenceEquals(second.Value, secondItem)
            && ReferenceEquals(third.Value, thirdItem)
            && ReferenceEquals(fifth.Value, fifthItem)
            && ReferenceEquals(other.Value, otherItem);

        second.Dispose();
        other.Dispose();
        nestedReplacement.Dispose();
        fifth.Dispose();
        primaryReplacement.Dispose();
        third.Dispose();

        await Assert.That(owned.Distinct().Count()).IsEqualTo(owned.Length);
        await Assert.That(stalePrimaryThrows && staleNestedThrows && activeValuesPreserved).IsTrue();
        // The first slot was occupied by the fourth rental when the primary returned.
        // Both released objects remain available through the slot and shared fallback.
        await Assert.That(owned.Contains(firstItem)).IsTrue();
    }

    [Test]
    // Keep other tests, including forced GC stress, outside the allocation measurement.
    [NotInParallel]
    [Arguments(2)]
    [Arguments(32)]
    [Arguments(64)]
    public async Task WarmDeepCollectionLeasesAllocateNothing(int depth)
    {
        var pool = new ListPool<int>(maxRetainedCapacity: 16, maxCapacity: 64);
        var active = new HashSet<List<int>>(64);
        for (int i = 0; i < 100; i++)
        {
            RentNested(pool, active, depth);
        }

        int allocatingIterations = 0;
        long before = GC.GetAllocatedBytesForCurrentThread();
        long previous = before;
        for (int i = 0; i < 100; i++)
        {
            RentNested(pool, active, depth);
            long current = GC.GetAllocatedBytesForCurrentThread();
            if (current != previous)
            {
                allocatingIterations++;
            }

            previous = current;
        }

        long allocated = previous - before;
        await Assert.That(allocated).IsEqualTo(0)
            .Because($"Warm leases must not allocate. {allocatingIterations} of 100 iterations allocated at depth {depth}.");
        await Assert.That(active.Count).IsEqualTo(0);
    }

    private static void RentNested(ListPool<int> pool, HashSet<List<int>> active, int depth)
    {
        using ListPool<int>.Lease lease = pool.RentScoped(out List<int> item);
        if (!active.Add(item))
        {
            throw new InvalidOperationException("Two active collection leases own the same list.");
        }

        item.Add(depth);
        if (depth > 1)
        {
            RentNested(pool, active, depth - 1);
        }

        if (!ReferenceEquals(lease.Value, item) || item.Count != 1 || item[0] != depth)
        {
            throw new InvalidOperationException("Nested rental invalidated an active collection lease.");
        }

        active.Remove(item);
    }

    [Test]
    public async Task NestedCollectionStateKeepsPoolsAndThreadsIndependent()
    {
        var firstPool = new ListPool<int>(maxRetainedCapacity: 16, maxCapacity: 64);
        var secondPool = new ListPool<int>(maxRetainedCapacity: 16, maxCapacity: 64);
        var active = new ConcurrentDictionary<List<int>, byte>();
        Task[] workers = Enumerable.Range(0, 4).Select(_ => Task.Run(() =>
        {
            for (int i = 0; i < 100; i++)
            {
                RentAcrossPools(firstPool, secondPool, active, 32);
            }
        })).ToArray();

        await Task.WhenAll(workers);
        await Assert.That(active.Count).IsEqualTo(0);
    }

    private static void RentAcrossPools(
        ListPool<int> firstPool,
        ListPool<int> secondPool,
        ConcurrentDictionary<List<int>, byte> active,
        int depth)
    {
        using ListPool<int>.Lease lease = firstPool.RentScoped();
        List<int> item = lease.Value;
        if (!active.TryAdd(item, 0))
        {
            throw new InvalidOperationException("Concurrent collection leases own the same list.");
        }

        item.Add(depth);
        if (depth > 1)
        {
            RentAcrossPools(secondPool, firstPool, active, depth - 1);
        }

        if (!ReferenceEquals(lease.Value, item) || item.Count != 1 || item[0] != depth
            || !active.TryRemove(item, out _))
        {
            throw new InvalidOperationException("Nested collection rental invalidated an active lease.");
        }
    }

    [Test]
    public async Task ScopedPoolsResetAndReuseEverySpecializedType()
    {
        var listPool = new ListPool<int>();
        var queuePool = new QueuePool<int>();
        var stackPool = new StackPool<int>();
        var dictionaryPool = new DictionaryPool<string, int>(StringComparer.OrdinalIgnoreCase);
        var hashSetPool = new HashSetPool<string>(StringComparer.OrdinalIgnoreCase);
        var builderPool = new StringBuilderPool();

        List<int> list;
        Queue<int> queue;
        Stack<int> stack;
        Dictionary<string, int> dictionary;
        HashSet<string> set;
        StringBuilder builder;

        {
            using ListPool<int>.Lease lease = listPool.RentScoped(out list);
            list.Add(1);
        }

        {
            using QueuePool<int>.Lease lease = queuePool.RentScoped(out queue);
            queue.Enqueue(1);
        }

        {
            using StackPool<int>.Lease lease = stackPool.RentScoped(out stack);
            stack.Push(1);
        }

        {
            using DictionaryPool<string, int>.Lease lease = dictionaryPool.RentScoped(out dictionary);
            dictionary["key"] = 1;
        }

        {
            using HashSetPool<string>.Lease lease = hashSetPool.RentScoped(out set);
            set.Add("value");
        }

        {
            using StringBuilderPool.Lease lease = builderPool.RentScoped(out builder);
            builder.Append('x');
        }

        bool listReused;
        bool queueReused;
        bool stackReused;
        bool dictionaryReused;
        bool setReused;
        bool builderReused;

        {
            using ListPool<int>.Lease lease = listPool.RentScoped();
            listReused = ReferenceEquals(lease.Value, list) && lease.Value.Count == 0;
        }

        {
            using QueuePool<int>.Lease lease = queuePool.RentScoped();
            queueReused = ReferenceEquals(lease.Value, queue) && lease.Value.Count == 0;
        }

        {
            using StackPool<int>.Lease lease = stackPool.RentScoped();
            stackReused = ReferenceEquals(lease.Value, stack) && lease.Value.Count == 0;
        }

        {
            using DictionaryPool<string, int>.Lease lease = dictionaryPool.RentScoped();
            dictionaryReused = ReferenceEquals(lease.Value, dictionary)
                && lease.Value.Count == 0
                && ReferenceEquals(lease.Value.Comparer, StringComparer.OrdinalIgnoreCase);
        }

        {
            using HashSetPool<string>.Lease lease = hashSetPool.RentScoped();
            setReused = ReferenceEquals(lease.Value, set)
                && lease.Value.Count == 0
                && ReferenceEquals(lease.Value.Comparer, StringComparer.OrdinalIgnoreCase);
        }

        {
            using StringBuilderPool.Lease lease = builderPool.RentScoped();
            builderReused = ReferenceEquals(lease.Value, builder) && lease.Value.Length == 0;
        }

        await Assert.That(listReused).IsTrue();
        await Assert.That(queueReused).IsTrue();
        await Assert.That(stackReused).IsTrue();
        await Assert.That(dictionaryReused).IsTrue();
        await Assert.That(setReused).IsTrue();
        await Assert.That(builderReused).IsTrue();
    }

    [Test]
    public async Task ScopedPoolsKeepCustomInstancesIsolated()
    {
        var firstPool = new ListPool<IsolationMarker>();
        var secondPool = new ListPool<IsolationMarker>();
        List<IsolationMarker> first;
        List<IsolationMarker> second;

        {
            using ListPool<IsolationMarker>.Lease lease = firstPool.RentScoped(out first);
        }

        {
            using ListPool<IsolationMarker>.Lease lease = secondPool.RentScoped(out second);
        }

        bool firstReused;
        bool secondReused;

        {
            using ListPool<IsolationMarker>.Lease lease = firstPool.RentScoped();
            firstReused = ReferenceEquals(lease.Value, first);
        }

        {
            using ListPool<IsolationMarker>.Lease lease = secondPool.RentScoped();
            secondReused = ReferenceEquals(lease.Value, second);
        }

        await Assert.That(first).IsNotSameReferenceAs(second);
        await Assert.That(firstReused).IsTrue();
        await Assert.That(secondReused).IsTrue();
    }

    [Test]
    public async Task NestedScopedLeasesPreserveBothRentals()
    {
        var pool = new ListPool<NestedMarker>(maxRetainedCapacity: 16, maxCapacity: 2);
        ListPool<NestedMarker>.Lease firstLease = pool.RentScoped();
        ListPool<NestedMarker>.Lease secondLease = pool.RentScoped();
        List<NestedMarker> first = firstLease.Value;
        List<NestedMarker> second = secondLease.Value;

        secondLease.Dispose();
        firstLease.Dispose();

        ListPool<NestedMarker>.Lease firstRentalLease = pool.RentScoped();
        ListPool<NestedMarker>.Lease secondRentalLease = pool.RentScoped();
        List<NestedMarker> firstRental = firstRentalLease.Value;
        List<NestedMarker> secondRental = secondRentalLease.Value;
        firstRentalLease.Dispose();
        secondRentalLease.Dispose();

        await Assert.That(first).IsNotSameReferenceAs(second);
        await Assert.That(new[] { firstRental, secondRental }).Contains(first);
        await Assert.That(new[] { firstRental, secondRental }).Contains(second);
    }

    [Test]
    public async Task ScopedLeaseCopiesReturnValueOnce()
    {
        var pool = new ListPool<CopyMarker>(maxRetainedCapacity: 16, maxCapacity: 2);
        ListPool<CopyMarker>.Lease lease = pool.RentScoped();
        ListPool<CopyMarker>.Lease stale = lease;
        List<CopyMarker> value = lease.Value;

        lease.Dispose();
        ListPool<CopyMarker>.Lease nextLease = pool.RentScoped();
        stale.Dispose();
        List<CopyMarker> concurrent = pool.Rent();
        bool nextReusedValue = ReferenceEquals(nextLease.Value, value);
        bool ownershipRemainedExclusive = !ReferenceEquals(nextLease.Value, concurrent);
        nextLease.Dispose();
        pool.Return(concurrent);

        await Assert.That(nextReusedValue).IsTrue();
        await Assert.That(ownershipRemainedExclusive).IsTrue();
    }

    [Test]
    public async Task ScopedLeaseValueThrowsAfterDispose()
    {
        var pool = new ListPool<ValueMarker>();
        ListPool<ValueMarker>.Lease lease = pool.RentScoped();
        lease.Dispose();

        bool threw = false;
        try
        {
            _ = lease.Value;
        }
        catch (ObjectDisposedException)
        {
            threw = true;
        }

        await Assert.That(threw).IsTrue();
    }

    [Test]
    public async Task ScopedPoolRejectsOversizedReturnedCollection()
    {
        var pool = new ListPool<object>(maxRetainedCapacity: 4, maxCapacity: 1);
        ListPool<object>.Lease lease = pool.RentScoped();
        List<object> oversized = lease.Value;
        oversized.EnsureCapacity(5);
        oversized.Add(new object());
        lease.Dispose();

        ListPool<object>.Lease replacementLease = pool.RentScoped();
        bool wasReplaced = !ReferenceEquals(replacementLease.Value, oversized);
        replacementLease.Dispose();

        await Assert.That(wasReplaced).IsTrue();
        await Assert.That(oversized).Count().IsEqualTo(1);
    }

    [Test]
    public async Task ScopedQueuePoolDiscardsOversizedQueueWithoutClearing()
    {
        var pool = new QueuePool<int>(maxRetainedCapacity: 16, maxCapacity: 1);
        QueuePool<int>.Lease lease = pool.RentScoped(out Queue<int> oversized);
        oversized.EnsureCapacity(32);
        oversized.Enqueue(42);
        lease.Dispose();

        QueuePool<int>.Lease replacementLease = pool.RentScoped(out Queue<int> replacement);
        int replacementCount = replacement.Count;
        replacementLease.Dispose();

        await Assert.That(replacement).IsNotSameReferenceAs(oversized);
        await Assert.That(replacementCount).IsEqualTo(0);
        await Assert.That(oversized.Single()).IsEqualTo(42);
    }

    [Test]
    public async Task ScopedStackPoolDiscardsOversizedStackWithoutClearing()
    {
        var pool = new StackPool<int>(maxRetainedCapacity: 16, maxCapacity: 1);
        StackPool<int>.Lease lease = pool.RentScoped(out Stack<int> oversized);
        oversized.EnsureCapacity(32);
        oversized.Push(42);
        lease.Dispose();

        StackPool<int>.Lease replacementLease = pool.RentScoped(out Stack<int> replacement);
        int replacementCount = replacement.Count;
        replacementLease.Dispose();

        await Assert.That(replacement).IsNotSameReferenceAs(oversized);
        await Assert.That(replacementCount).IsEqualTo(0);
        await Assert.That(oversized.Single()).IsEqualTo(42);
    }

    [Test]
    public async Task ScopedDictionaryPoolDiscardsOversizedDictionaryWithoutClearing()
    {
        var pool = new DictionaryPool<int, int>(maxRetainedCapacity: 16, maxCapacity: 1);
        DictionaryPool<int, int>.Lease lease = pool.RentScoped(out Dictionary<int, int> oversized);
        oversized.EnsureCapacity(32);
        oversized.Add(1, 42);
        lease.Dispose();

        DictionaryPool<int, int>.Lease replacementLease = pool.RentScoped(out Dictionary<int, int> replacement);
        int replacementCount = replacement.Count;
        replacementLease.Dispose();

        await Assert.That(replacement).IsNotSameReferenceAs(oversized);
        await Assert.That(replacementCount).IsEqualTo(0);
        await Assert.That(oversized.Single()).IsEqualTo(new KeyValuePair<int, int>(1, 42));
    }

    [Test]
    public async Task ScopedHashSetPoolDiscardsOversizedHashSetWithoutClearing()
    {
        var pool = new HashSetPool<int>(maxRetainedCapacity: 16, maxCapacity: 1);
        HashSetPool<int>.Lease lease = pool.RentScoped(out HashSet<int> oversized);
        oversized.EnsureCapacity(32);
        oversized.Add(42);
        lease.Dispose();

        HashSetPool<int>.Lease replacementLease = pool.RentScoped(out HashSet<int> replacement);
        int replacementCount = replacement.Count;
        replacementLease.Dispose();

        await Assert.That(replacement).IsNotSameReferenceAs(oversized);
        await Assert.That(replacementCount).IsEqualTo(0);
        await Assert.That(oversized.Single()).IsEqualTo(42);
    }

    [Test]
    public async Task ScopedStringBuilderPoolDiscardsOversizedStringBuilderWithoutClearing()
    {
        var pool = new StringBuilderPool(maxRetainedCapacity: 16, maxCapacity: 1);
        StringBuilderPool.Lease lease = pool.RentScoped(out StringBuilder oversized);
        oversized.EnsureCapacity(32);
        oversized.Append("text");
        lease.Dispose();

        StringBuilderPool.Lease replacementLease = pool.RentScoped(out StringBuilder replacement);
        int replacementLength = replacement.Length;
        replacementLease.Dispose();

        await Assert.That(replacement).IsNotSameReferenceAs(oversized);
        await Assert.That(replacementLength).IsEqualTo(0);
        await Assert.That(oversized.ToString()).IsEqualTo("text");
    }

    [Test]
    public async Task WarmScopedPoolAllocatesNothing()
    {
        var pool = new ListPool<AllocationMarker>();

        {
            using ListPool<AllocationMarker>.Lease lease = pool.RentScoped();
            _ = lease.Value.Count;
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        int total = 0;

        for (int i = 0; i < 1_000; i++)
        {
            using ListPool<AllocationMarker>.Lease lease = pool.RentScoped();
            total += lease.Value.Count;
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        await Assert.That(total).IsEqualTo(0);
        await Assert.That(allocated).IsEqualTo(0);
    }

    [Test]
    public async Task ConcurrentFirstScopedRentKeepsOwnershipExclusive()
    {
        const int ThreadCount = 8;
        var pool = new ListPool<ConcurrentMarker>();
        var start = new ManualResetEventSlim();
        var allRented = new CountdownEvent(ThreadCount);
        var release = new ManualResetEventSlim();
        var active = new ConcurrentDictionary<List<ConcurrentMarker>, byte>();
        var failures = new ConcurrentQueue<Exception>();
        var threads = new Thread[ThreadCount];

        for (int i = 0; i < threads.Length; i++)
        {
            threads[i] = new Thread(() =>
            {
                bool signaled = false;
                try
                {
                    start.Wait();
                    using ListPool<ConcurrentMarker>.Lease lease = pool.RentScoped();
                    if (!active.TryAdd(lease.Value, 0))
                    {
                        throw new InvalidOperationException("A scoped value had multiple owners.");
                    }

                    allRented.Signal();
                    signaled = true;
                    if (!release.Wait(TimeSpan.FromSeconds(10)))
                    {
                        throw new TimeoutException("Timed out waiting to release scoped values.");
                    }

                    _ = active.TryRemove(lease.Value, out _);
                }
                catch (Exception exception)
                {
                    failures.Enqueue(exception);
                }
                finally
                {
                    if (!signaled)
                    {
                        allRented.Signal();
                    }
                }
            });
            threads[i].Start();
        }

        start.Set();
        bool allThreadsRented = allRented.Wait(TimeSpan.FromSeconds(10));
        release.Set();
        foreach (Thread thread in threads)
        {
            thread.Join();
        }

        await Assert.That(allThreadsRented).IsTrue();
        await Assert.That(failures).IsEmpty();
    }

    private sealed class IsolationMarker;

    private sealed class NestedMarker;

    private sealed class CopyMarker;

    private sealed class ValueMarker;

    private sealed class AllocationMarker;

    private sealed class ConcurrentMarker;
}
