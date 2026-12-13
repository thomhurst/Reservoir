using System.Text;

namespace Reservoir.Tests;

public class CollectionPoolTests
{
    [Test]
    public async Task ListPoolClearsAndReusesList()
    {
        var pool = new ListPool<int>(maxRetainedCapacity: 16, maxCapacity: 1);
        List<int> expected = pool.Rent();
        expected.Add(42);

        pool.Return(expected);
        List<int> actual = pool.Rent();

        await Assert.That(actual).IsSameReferenceAs(expected);
        await Assert.That(actual).IsEmpty();
    }

    [Test]
    public async Task DictionaryPoolClearsAndPreservesComparer()
    {
        var pool = new DictionaryPool<string, int>(
            StringComparer.OrdinalIgnoreCase,
            maxRetainedCapacity: 16,
            maxCapacity: 1);
        Dictionary<string, int> expected = pool.Rent();
        expected["KEY"] = 42;

        pool.Return(expected);
        Dictionary<string, int> actual = pool.Rent();

        await Assert.That(actual).IsSameReferenceAs(expected);
        await Assert.That(actual).IsEmpty();
        await Assert.That(actual.Comparer).IsSameReferenceAs(StringComparer.OrdinalIgnoreCase);
    }

    [Test]
    public async Task HashSetPoolClearsAndPreservesComparer()
    {
        var pool = new HashSetPool<string>(
            StringComparer.OrdinalIgnoreCase,
            maxRetainedCapacity: 16,
            maxCapacity: 1);
        HashSet<string> expected = pool.Rent();
        expected.Add("VALUE");

        pool.Return(expected);
        HashSet<string> actual = pool.Rent();

        await Assert.That(actual).IsSameReferenceAs(expected);
        await Assert.That(actual).IsEmpty();
        await Assert.That(actual.Comparer).IsSameReferenceAs(StringComparer.OrdinalIgnoreCase);
    }

    [Test]
    public async Task DictionaryPoolDiscardsDictionaryWithDifferentComparer()
    {
        var pool = new DictionaryPool<string, int>(StringComparer.OrdinalIgnoreCase);
        var incompatible = new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["key"] = 42,
        };

        pool.Return(incompatible);
        Dictionary<string, int> rented = pool.Rent();

        await Assert.That(rented).IsNotSameReferenceAs(incompatible);
        await Assert.That(rented.Comparer).IsSameReferenceAs(StringComparer.OrdinalIgnoreCase);
        await Assert.That(incompatible).ContainsKey("key");
    }

    [Test]
    public async Task HashSetPoolDiscardsSetWithDifferentComparer()
    {
        var pool = new HashSetPool<string>(StringComparer.OrdinalIgnoreCase);
        var incompatible = new HashSet<string>(StringComparer.Ordinal) { "value" };

        pool.Return(incompatible);
        HashSet<string> rented = pool.Rent();

        await Assert.That(rented).IsNotSameReferenceAs(incompatible);
        await Assert.That(rented.Comparer).IsSameReferenceAs(StringComparer.OrdinalIgnoreCase);
        await Assert.That(incompatible).Contains("value");
    }

    [Test]
    public async Task DictionaryPoolRejectsEqualButDistinctComparer()
    {
        var configured = new OrdinalComparer();
        var other = new OrdinalComparer();

        await Assert.That(other).IsNotSameReferenceAs(configured);
        await Assert.That(other).IsEqualTo(configured);

        var pool = new DictionaryPool<string, int>(configured, maxRetainedCapacity: 16, maxCapacity: 1);
        var incompatible = new Dictionary<string, int>(other) { ["key"] = 42 };

        pool.Return(incompatible);
        Dictionary<string, int> rented = pool.Rent();

        await Assert.That(rented).IsNotSameReferenceAs(incompatible);
        await Assert.That(rented.Comparer).IsSameReferenceAs(configured);

        pool.Return(rented);

        await Assert.That(pool.Rent()).IsSameReferenceAs(rented);
    }

    [Test]
    public async Task HashSetPoolRejectsEqualButDistinctComparer()
    {
        var configured = new OrdinalComparer();
        var other = new OrdinalComparer();

        await Assert.That(other).IsNotSameReferenceAs(configured);
        await Assert.That(other).IsEqualTo(configured);

        var pool = new HashSetPool<string>(configured, maxRetainedCapacity: 16, maxCapacity: 1);
        var incompatible = new HashSet<string>(other) { "value" };

        pool.Return(incompatible);
        HashSet<string> rented = pool.Rent();

        await Assert.That(rented).IsNotSameReferenceAs(incompatible);
        await Assert.That(rented.Comparer).IsSameReferenceAs(configured);

        pool.Return(rented);

        await Assert.That(pool.Rent()).IsSameReferenceAs(rented);
    }

    [Test]
    public async Task StackPoolClearsAndReusesStack()
    {
        var pool = new StackPool<int>(maxRetainedCapacity: 16, maxCapacity: 1);
        Stack<int> expected = pool.Rent();
        expected.Push(42);

        pool.Return(expected);
        Stack<int> actual = pool.Rent();

        await Assert.That(actual).IsSameReferenceAs(expected);
        await Assert.That(actual).IsEmpty();
    }

    [Test]
    public async Task QueuePoolClearsAndReusesQueue()
    {
        var pool = new QueuePool<int>(maxRetainedCapacity: 16, maxCapacity: 1);
        Queue<int> expected = pool.Rent();
        expected.Enqueue(42);

        pool.Return(expected);
        Queue<int> actual = pool.Rent();

        await Assert.That(actual).IsSameReferenceAs(expected);
        await Assert.That(actual).IsEmpty();
    }

    [Test]
    [Arguments(0)]
    [Arguments(1)]
    public async Task StringBuilderPoolClearsAndReusesBuilder(int length)
    {
        var pool = new StringBuilderPool(maxRetainedCapacity: 16, maxCapacity: 1);
        StringBuilder expected = pool.Rent();
        expected.Append('x', length);

        pool.Return(expected);
        StringBuilder actual = pool.Rent();

        await Assert.That(actual).IsSameReferenceAs(expected);
        await Assert.That(actual.Length).IsEqualTo(0);
    }

    [Test]
    public async Task StringBuilderPoolDiscardsBuilderWithRestrictedMaximumCapacity()
    {
        var pool = new StringBuilderPool(maxRetainedCapacity: 16, maxCapacity: 1);
        var incompatible = new StringBuilder(capacity: 1, maxCapacity: 1);
        incompatible.Append('x');

        pool.Return(incompatible);
        StringBuilder rented = pool.Rent();

        await Assert.That(rented).IsNotSameReferenceAs(incompatible);
        await Assert.That(rented.MaxCapacity).IsEqualTo(int.MaxValue);
        await Assert.That(incompatible.ToString()).IsEqualTo("x");
    }

    [Test]
    [Arguments("list")]
    [Arguments("dictionary")]
    [Arguments("hash-set")]
    [Arguments("stack")]
    [Arguments("queue")]
    [Arguments("string-builder")]
    public async Task InstancesWithinCapacityLimitAreRetained(string poolType)
    {
        const int MaximumRetainedCapacity = 16;
        object returned;
        object rented;

        switch (poolType)
        {
            case "list":
                var listPool = new ListPool<int>(MaximumRetainedCapacity, 1);
                List<int> list = listPool.Rent();
                list.EnsureCapacity(8);
                listPool.Return(list);
                returned = list;
                rented = listPool.Rent();
                break;
            case "dictionary":
                var dictionaryPool = new DictionaryPool<int, int>(MaximumRetainedCapacity, 1);
                Dictionary<int, int> dictionary = dictionaryPool.Rent();
                dictionary.EnsureCapacity(8);
                dictionaryPool.Return(dictionary);
                returned = dictionary;
                rented = dictionaryPool.Rent();
                break;
            case "hash-set":
                var setPool = new HashSetPool<int>(MaximumRetainedCapacity, 1);
                HashSet<int> set = setPool.Rent();
                set.EnsureCapacity(8);
                setPool.Return(set);
                returned = set;
                rented = setPool.Rent();
                break;
            case "stack":
                var stackPool = new StackPool<int>(MaximumRetainedCapacity, 1);
                Stack<int> stack = stackPool.Rent();
                stack.EnsureCapacity(8);
                stackPool.Return(stack);
                returned = stack;
                rented = stackPool.Rent();
                break;
            case "queue":
                var queuePool = new QueuePool<int>(MaximumRetainedCapacity, 1);
                Queue<int> queue = queuePool.Rent();
                queue.EnsureCapacity(8);
                queuePool.Return(queue);
                returned = queue;
                rented = queuePool.Rent();
                break;
            case "string-builder":
                var builderPool = new StringBuilderPool(maxRetainedCapacity: 32, maxCapacity: 1);
                StringBuilder builder = builderPool.Rent();
                builder.EnsureCapacity(24);
                builderPool.Return(builder);
                returned = builder;
                rented = builderPool.Rent();
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(poolType));
        }

        await Assert.That(rented).IsSameReferenceAs(returned);
    }

    [Test]
    [Arguments("list")]
    [Arguments("dictionary")]
    [Arguments("hash-set")]
    [Arguments("stack")]
    [Arguments("queue")]
    [Arguments("string-builder")]
    public async Task OversizedInstancesAreDiscarded(string poolType)
    {
        object returned;
        object replacement;

        switch (poolType)
        {
            case "list":
                var listPool = new ListPool<int>(4, 1);
                List<int> list = listPool.Rent();
                list.Capacity = 8;
                listPool.Return(list);
                returned = list;
                replacement = listPool.Rent();
                break;
            case "dictionary":
                var dictionaryPool = new DictionaryPool<int, int>(4, 1);
                Dictionary<int, int> dictionary = dictionaryPool.Rent();
                dictionary.EnsureCapacity(8);
                dictionaryPool.Return(dictionary);
                returned = dictionary;
                replacement = dictionaryPool.Rent();
                break;
            case "hash-set":
                var setPool = new HashSetPool<int>(4, 1);
                HashSet<int> set = setPool.Rent();
                set.EnsureCapacity(8);
                setPool.Return(set);
                returned = set;
                replacement = setPool.Rent();
                break;
            case "stack":
                var stackPool = new StackPool<int>(4, 1);
                Stack<int> stack = stackPool.Rent();
                stack.EnsureCapacity(8);
                stackPool.Return(stack);
                returned = stack;
                replacement = stackPool.Rent();
                break;
            case "queue":
                var queuePool = new QueuePool<int>(4, 1);
                Queue<int> queue = queuePool.Rent();
                queue.EnsureCapacity(8);
                queuePool.Return(queue);
                returned = queue;
                replacement = queuePool.Rent();
                break;
            case "string-builder":
                var builderPool = new StringBuilderPool(4, 1);
                StringBuilder builder = builderPool.Rent();
                builder.Capacity = 8;
                builderPool.Return(builder);
                returned = builder;
                replacement = builderPool.Rent();
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(poolType));
        }

        await Assert.That(replacement).IsNotSameReferenceAs(returned);
    }

    [Test]
    [Arguments("list")]
    [Arguments("dictionary")]
    [Arguments("hash-set")]
    [Arguments("stack")]
    [Arguments("queue")]
    [Arguments("string-builder")]
    public async Task RejectedOversizedInstancesAreNotCleared(string poolType)
    {
        const int MaximumRetainedCapacity = 4;
        const int ElementCount = 8;
        int count;

        switch (poolType)
        {
            case "list":
                var listPool = new ListPool<object>(MaximumRetainedCapacity, 1);
                var list = new List<object>(ElementCount);
                list.AddRange(Enumerable.Repeat(new object(), ElementCount));
                listPool.Return(list);
                count = list.Count;
                break;
            case "dictionary":
                var dictionaryPool = new DictionaryPool<int, object>(MaximumRetainedCapacity, 1);
                var dictionary = Enumerable.Range(0, ElementCount)
                    .ToDictionary(static value => value, static _ => new object());
                dictionaryPool.Return(dictionary);
                count = dictionary.Count;
                break;
            case "hash-set":
                var setPool = new HashSetPool<object>(MaximumRetainedCapacity, 1);
                var set = Enumerable.Range(0, ElementCount)
                    .Select(static _ => new object())
                    .ToHashSet();
                setPool.Return(set);
                count = set.Count;
                break;
            case "stack":
                var stackPool = new StackPool<object>(MaximumRetainedCapacity, 1);
                var stack = new Stack<object>(Enumerable.Repeat(new object(), ElementCount));
                stackPool.Return(stack);
                count = stack.Count;
                break;
            case "queue":
                var queuePool = new QueuePool<object>(MaximumRetainedCapacity, 1);
                var queue = new Queue<object>(Enumerable.Repeat(new object(), ElementCount));
                queuePool.Return(queue);
                count = queue.Count;
                break;
            case "string-builder":
                var builderPool = new StringBuilderPool(MaximumRetainedCapacity, 1);
                var builder = new StringBuilder(capacity: ElementCount);
                builder.Append('x', ElementCount);
                builderPool.Return(builder);
                count = builder.Length;
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(poolType));
        }

        await Assert.That(count).IsEqualTo(ElementCount);
    }

    [Test]
    public async Task WarmSharedListPoolRentAndReturnAllocatesNothing()
    {
        ListPool<int> pool = ListPool<int>.Shared;
        List<int> warm = pool.Rent();
        pool.Return(warm);

        long before = GC.GetAllocatedBytesForCurrentThread();

        for (int i = 0; i < 1_000; i++)
        {
            List<int> list = pool.Rent();
            pool.Return(list);
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        await Assert.That(allocated).IsEqualTo(0);
    }
    [Test]
    public async Task InvalidLimitsThrow()
    {
        await Assert.That(() => new ListPool<int>(-1)).Throws<ArgumentOutOfRangeException>();
        await Assert.That(() => new StringBuilderPool(16, 0)).Throws<ArgumentOutOfRangeException>();
    }

    [Test]
    [Arguments("list")]
    [Arguments("dictionary")]
    [Arguments("hash-set")]
    [Arguments("stack")]
    [Arguments("queue")]
    public async Task InstancesAtCapacityLimitAreRetained(string poolType)
    {
        // Each limit is the capacity the collection reaches after EnsureCapacity(8), so the
        // returned instance sits exactly on the limit, which is still within it.
        object returned;
        object rented;

        switch (poolType)
        {
            case "list":
                var probeList = new List<int>();
                probeList.EnsureCapacity(8);
                var listPool = new ListPool<int>(probeList.Capacity, 1);
                List<int> list = listPool.Rent();
                list.EnsureCapacity(8);
                listPool.Return(list);
                returned = list;
                rented = listPool.Rent();
                break;
            case "dictionary":
                var dictionaryPool = new DictionaryPool<int, int>(new Dictionary<int, int>().EnsureCapacity(8), 1);
                Dictionary<int, int> dictionary = dictionaryPool.Rent();
                dictionary.EnsureCapacity(8);
                dictionaryPool.Return(dictionary);
                returned = dictionary;
                rented = dictionaryPool.Rent();
                break;
            case "hash-set":
                var setPool = new HashSetPool<int>(new HashSet<int>().EnsureCapacity(8), 1);
                HashSet<int> set = setPool.Rent();
                set.EnsureCapacity(8);
                setPool.Return(set);
                returned = set;
                rented = setPool.Rent();
                break;
            case "stack":
                var stackPool = new StackPool<int>(new Stack<int>().EnsureCapacity(8), 1);
                Stack<int> stack = stackPool.Rent();
                stack.EnsureCapacity(8);
                stackPool.Return(stack);
                returned = stack;
                rented = stackPool.Rent();
                break;
            case "queue":
                var queuePool = new QueuePool<int>(new Queue<int>().EnsureCapacity(8), 1);
                Queue<int> queue = queuePool.Rent();
                queue.EnsureCapacity(8);
                queuePool.Return(queue);
                returned = queue;
                rented = queuePool.Rent();
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(poolType));
        }

        await Assert.That(rented).IsSameReferenceAs(returned);
    }

    [Test]
    [Arguments("dictionary")]
    [Arguments("hash-set")]
    [Arguments("stack")]
    [Arguments("queue")]
    public async Task InstancesOneOverCapacityLimitAreDiscarded(string poolType)
    {
        // Each limit is one below the capacity the collection reaches after EnsureCapacity(8), so
        // the retained-capacity check must read the real backing capacity to reject it.
        object returned;
        object rented;
        int count;

        switch (poolType)
        {
            case "dictionary":
                var dictionaryPool = new DictionaryPool<int, int>(new Dictionary<int, int>().EnsureCapacity(8) - 1, 1);
                Dictionary<int, int> dictionary = dictionaryPool.Rent();
                dictionary.EnsureCapacity(8);
                dictionary.Add(1, 1);
                dictionaryPool.Return(dictionary);
                returned = dictionary;
                count = dictionary.Count;
                rented = dictionaryPool.Rent();
                break;
            case "hash-set":
                var setPool = new HashSetPool<int>(new HashSet<int>().EnsureCapacity(8) - 1, 1);
                HashSet<int> set = setPool.Rent();
                set.EnsureCapacity(8);
                set.Add(1);
                setPool.Return(set);
                returned = set;
                count = set.Count;
                rented = setPool.Rent();
                break;
            case "stack":
                var stackPool = new StackPool<int>(new Stack<int>().EnsureCapacity(8) - 1, 1);
                Stack<int> stack = stackPool.Rent();
                stack.EnsureCapacity(8);
                stack.Push(1);
                stackPool.Return(stack);
                returned = stack;
                count = stack.Count;
                rented = stackPool.Rent();
                break;
            case "queue":
                var queuePool = new QueuePool<int>(new Queue<int>().EnsureCapacity(8) - 1, 1);
                Queue<int> queue = queuePool.Rent();
                queue.EnsureCapacity(8);
                queue.Enqueue(1);
                queuePool.Return(queue);
                returned = queue;
                count = queue.Count;
                rented = queuePool.Rent();
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(poolType));
        }

        await Assert.That(rented).IsNotSameReferenceAs(returned);
        await Assert.That(count).IsEqualTo(1);
    }

    [Test]
    public async Task ReturningNullThrows()
    {
        await AssertNullParameter(() => new ListPool<int>().Return(null!), "list");
        await AssertNullParameter(() => new DictionaryPool<int, int>().Return(null!), "dictionary");
        await AssertNullParameter(() => new HashSetPool<int>().Return(null!), "set");
        await AssertNullParameter(() => new StackPool<int>().Return(null!), "stack");
        await AssertNullParameter(() => new QueuePool<int>().Return(null!), "queue");
        await AssertNullParameter(() => new StringBuilderPool().Return(null!), "builder");

        static async Task AssertNullParameter(Action action, string expectedName)
        {
            ArgumentNullException? error = await Assert.That(action).Throws<ArgumentNullException>();

            await Assert.That(error?.ParamName).IsEqualTo(expectedName);
        }
    }

    [Test]
    public async Task MaximumRetainedReportsConfiguredCapacity()
    {
        await Assert.That(new ListPool<int>(16, 3).MaximumRetained).IsEqualTo(3);
        await Assert.That(new DictionaryPool<int, int>(16, 3).MaximumRetained).IsEqualTo(3);
        await Assert.That(new HashSetPool<int>(16, 3).MaximumRetained).IsEqualTo(3);
        await Assert.That(new StackPool<int>(16, 3).MaximumRetained).IsEqualTo(3);
        await Assert.That(new QueuePool<int>(16, 3).MaximumRetained).IsEqualTo(3);
        await Assert.That(new StringBuilderPool(16, 3).MaximumRetained).IsEqualTo(3);
    }

    private sealed record OrdinalComparer : IEqualityComparer<string>
    {
        public bool Equals(string? x, string? y)
        {
            return StringComparer.Ordinal.Equals(x, y);
        }

        public int GetHashCode(string obj)
        {
            return StringComparer.Ordinal.GetHashCode(obj);
        }
    }
}
