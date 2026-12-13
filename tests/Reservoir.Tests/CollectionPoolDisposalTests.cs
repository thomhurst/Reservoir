namespace Reservoir.Tests;

public class CollectionPoolDisposalTests
{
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

    private sealed class DisposableList(int capacity) : List<int>(capacity), IDisposable
    {
        internal int DisposeCount;

        public void Dispose()
        {
            DisposeCount++;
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
