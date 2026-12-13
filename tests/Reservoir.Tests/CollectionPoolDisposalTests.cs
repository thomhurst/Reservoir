namespace Reservoir.Tests;

public class CollectionPoolDisposalTests
{
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task FullListPoolDisposesOnlyTheDiscardedListAsync(bool returnLeaseFirst)
    {
        var pool = new ListPool<int>(maxRetainedCapacity: 64, maxCapacity: 1);
        var seeded = new DisposableList(4);
        var manual = new DisposableList(4) { 2 };
        pool.Return(seeded);
        ListPool<int>.Lease lease = pool.RentScoped(out List<int> rented);
        rented.Add(1);

        if (returnLeaseFirst)
        {
            lease.Dispose();
        }
        else
        {
            pool.Return(manual);
        }

        int disposalsAfterFirst = seeded.DisposeCount + manual.DisposeCount;

        if (returnLeaseFirst)
        {
            pool.Return(manual);
        }
        else
        {
            lease.Dispose();
        }

        int disposalsAfterBoth = seeded.DisposeCount + manual.DisposeCount;
        DisposableList survivor = seeded.DisposeCount == 0 ? seeded : manual;
        List<int> retained = pool.Rent();

        // Leave the slot empty so a repeated return would be observable on the next rent.
        lease.Dispose();
        List<int> next = pool.Rent();

        await Assert.That(rented).IsSameReferenceAs(seeded);
        await Assert.That(disposalsAfterFirst).IsEqualTo(0);
        await Assert.That(disposalsAfterBoth).IsEqualTo(1);
        await Assert.That(retained).IsSameReferenceAs(survivor);
        await Assert.That(retained).IsEmpty();
        await Assert.That(survivor.DisposeCount).IsEqualTo(0);
        await Assert.That(seeded.DisposeCount + manual.DisposeCount).IsEqualTo(1);
        await Assert.That(next).IsNotSameReferenceAs(seeded);
        await Assert.That(next).IsNotSameReferenceAs(manual);
    }

    [Test]
    public async Task ListPoolDisposesOversizedListOnceAsync()
    {
        var pool = new ListPool<int>(maxRetainedCapacity: 4, maxCapacity: 1);
        var item = new DisposableList(8);
        item.Add(42);

        pool.Return(item);

        await Assert.That(item.DisposeCount).IsEqualTo(1);
        await Assert.That(pool.Rent()).IsNotSameReferenceAs(item);
        await Assert.That(item.DisposeCount).IsEqualTo(1);
    }

    [Test]
    public async Task ThrowingOversizedListDisposalInvalidatesAllLeaseCopiesAsync()
    {
        var pool = new ListPool<int>(maxRetainedCapacity: 4, maxCapacity: 1);
        var expected = new InvalidOperationException("List cleanup failed");
        var seeded = new DisposableList(4, expected);
        pool.Return(seeded);

        ListPool<int>.Lease original = pool.RentScoped(out List<int> rented);
        ListPool<int>.Lease copy = original;
        rented.Capacity = 8;
        InvalidOperationException? observed = null;

        try
        {
            original.Dispose();
        }
        catch (InvalidOperationException exception)
        {
            observed = exception;
        }

        bool originalDisposed = IsDisposed(original);
        bool copyDisposed = IsDisposed(copy);

        ListPool<int>.Lease next = pool.RentScoped(out List<int> replacement);
        replacement.Add(42);
        copy.Dispose();
        original.Dispose();
        copy.Dispose();
        List<int> current = next.Value;
        int marker = current.Single();
        next.Dispose();

        await Assert.That(rented).IsSameReferenceAs(seeded);
        await Assert.That(observed).IsSameReferenceAs(expected);
        await Assert.That(seeded.DisposeCount).IsEqualTo(1);
        await Assert.That(originalDisposed).IsTrue();
        await Assert.That(copyDisposed).IsTrue();
        await Assert.That(replacement).IsNotSameReferenceAs(rented);
        await Assert.That(current).IsSameReferenceAs(replacement);
        await Assert.That(marker).IsEqualTo(42);

        static bool IsDisposed(ListPool<int>.Lease lease)
        {
            try
            {
                _ = lease.Value;
                return false;
            }
            catch (ObjectDisposedException)
            {
                return true;
            }
        }
    }

    [Test]
    public async Task ListPoolReusesCompatibleListWithoutDisposingItAsync()
    {
        var pool = new ListPool<int>(maxRetainedCapacity: 4, maxCapacity: 1);
        var item = new DisposableList(1);
        item.Add(42);

        pool.Return(item);

        await Assert.That(item.DisposeCount).IsEqualTo(0);
        await Assert.That(pool.Rent()).IsSameReferenceAs(item);
        await Assert.That(item.DisposeCount).IsEqualTo(0);
    }

    [Test]
    public async Task QueuePoolDisposesOversizedQueueOnceAsync()
    {
        var pool = new QueuePool<int>(maxRetainedCapacity: 4, maxCapacity: 1);
        var item = new DisposableQueue(8);
        item.Enqueue(42);

        pool.Return(item);

        await Assert.That(item.DisposeCount).IsEqualTo(1);
        await Assert.That(pool.Rent()).IsNotSameReferenceAs(item);
        await Assert.That(item.DisposeCount).IsEqualTo(1);
    }

    [Test]
    public async Task StackPoolDisposesOversizedStackOnceAsync()
    {
        var pool = new StackPool<int>(maxRetainedCapacity: 4, maxCapacity: 1);
        var item = new DisposableStack(8);
        item.Push(42);

        pool.Return(item);

        await Assert.That(item.DisposeCount).IsEqualTo(1);
        await Assert.That(pool.Rent()).IsNotSameReferenceAs(item);
        await Assert.That(item.DisposeCount).IsEqualTo(1);
    }

    [Test]
    public async Task DictionaryPoolDisposesOversizedDictionaryOnceAsync()
    {
        var pool = new DictionaryPool<string, int>(StringComparer.Ordinal, maxRetainedCapacity: 4, maxCapacity: 1);
        var item = new DisposableDictionary(8, StringComparer.Ordinal);
        item.Add("key", 42);

        pool.Return(item);

        await Assert.That(item.DisposeCount).IsEqualTo(1);
        await Assert.That(pool.Rent()).IsNotSameReferenceAs(item);
        await Assert.That(item.DisposeCount).IsEqualTo(1);
    }

    [Test]
    public async Task DictionaryPoolDisposesDictionaryWithMismatchedComparerOnceAsync()
    {
        var pool = new DictionaryPool<string, int>(StringComparer.Ordinal, maxRetainedCapacity: 4, maxCapacity: 1);
        var item = new DisposableDictionary(1, StringComparer.OrdinalIgnoreCase);
        item.Add("key", 42);

        pool.Return(item);

        await Assert.That(item.DisposeCount).IsEqualTo(1);
        await Assert.That(pool.Rent()).IsNotSameReferenceAs(item);
        await Assert.That(item.DisposeCount).IsEqualTo(1);
    }

    [Test]
    public async Task HashSetPoolDisposesOversizedHashSetOnceAsync()
    {
        var pool = new HashSetPool<string>(StringComparer.Ordinal, maxRetainedCapacity: 4, maxCapacity: 1);
        var item = new DisposableHashSet(8, StringComparer.Ordinal);
        item.Add("value");

        pool.Return(item);

        await Assert.That(item.DisposeCount).IsEqualTo(1);
        await Assert.That(pool.Rent()).IsNotSameReferenceAs(item);
        await Assert.That(item.DisposeCount).IsEqualTo(1);
    }

    [Test]
    public async Task HashSetPoolDisposesHashSetWithMismatchedComparerOnceAsync()
    {
        var pool = new HashSetPool<string>(StringComparer.Ordinal, maxRetainedCapacity: 4, maxCapacity: 1);
        var item = new DisposableHashSet(1, StringComparer.OrdinalIgnoreCase);
        item.Add("value");

        pool.Return(item);

        await Assert.That(item.DisposeCount).IsEqualTo(1);
        await Assert.That(pool.Rent()).IsNotSameReferenceAs(item);
        await Assert.That(item.DisposeCount).IsEqualTo(1);
    }

    private sealed class DisposableList(int capacity, Exception? disposeError = null) : List<int>(capacity), IDisposable
    {
        internal int DisposeCount;

        public void Dispose()
        {
            DisposeCount++;

            if (disposeError is not null)
            {
                throw disposeError;
            }
        }
    }

    private sealed class DisposableQueue(int capacity) : Queue<int>(capacity), IDisposable
    {
        internal int DisposeCount;

        public void Dispose()
        {
            DisposeCount++;
        }
    }

    private sealed class DisposableStack(int capacity) : Stack<int>(capacity), IDisposable
    {
        internal int DisposeCount;

        public void Dispose()
        {
            DisposeCount++;
        }
    }

    private sealed class DisposableDictionary(int capacity, StringComparer comparer) : Dictionary<string, int>(capacity, comparer), IDisposable
    {
        internal int DisposeCount;

        public void Dispose()
        {
            DisposeCount++;
        }
    }

    private sealed class DisposableHashSet(int capacity, StringComparer comparer) : HashSet<string>(capacity, comparer), IDisposable
    {
        internal int DisposeCount;

        public void Dispose()
        {
            DisposeCount++;
        }
    }
}
