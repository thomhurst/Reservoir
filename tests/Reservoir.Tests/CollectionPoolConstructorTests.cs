using System.Text;

namespace Reservoir.Tests;

public class CollectionPoolConstructorTests
{
    private const int CapacityLimit = 17;

    [Test]
    public async Task ListPoolReportsRetentionLimitsAsync()
    {
        var pool = new ListPool<int>();
        var custom = new ListPool<int>(maxRetainedCapacity: CapacityLimit, maxCapacity: 3);

        await AssertDefaultCountAsync(ListPool<int>.Shared.MaximumRetained, pool.MaximumRetained);
        await AssertLimitsAsync(
            ListPool<int>.DefaultMaximumRetainedCapacity,
            ListPool<int>.Shared.MaximumRetainedCapacity,
            pool.MaximumRetainedCapacity,
            custom.MaximumRetainedCapacity,
            custom.MaximumRetained,
            expectedCapacity: 1024);
    }

    [Test]
    public async Task QueuePoolReportsRetentionLimitsAsync()
    {
        var pool = new QueuePool<int>();
        var custom = new QueuePool<int>(maxRetainedCapacity: CapacityLimit, maxCapacity: 3);

        await AssertDefaultCountAsync(QueuePool<int>.Shared.MaximumRetained, pool.MaximumRetained);
        await AssertLimitsAsync(
            QueuePool<int>.DefaultMaximumRetainedCapacity,
            QueuePool<int>.Shared.MaximumRetainedCapacity,
            pool.MaximumRetainedCapacity,
            custom.MaximumRetainedCapacity,
            custom.MaximumRetained,
            expectedCapacity: 1024);
    }

    [Test]
    public async Task StackPoolReportsRetentionLimitsAsync()
    {
        var pool = new StackPool<int>();
        var custom = new StackPool<int>(maxRetainedCapacity: CapacityLimit, maxCapacity: 3);

        await AssertDefaultCountAsync(StackPool<int>.Shared.MaximumRetained, pool.MaximumRetained);
        await AssertLimitsAsync(
            StackPool<int>.DefaultMaximumRetainedCapacity,
            StackPool<int>.Shared.MaximumRetainedCapacity,
            pool.MaximumRetainedCapacity,
            custom.MaximumRetainedCapacity,
            custom.MaximumRetained,
            expectedCapacity: 1024);
    }

    [Test]
    public async Task StringBuilderPoolReportsRetentionLimitsAsync()
    {
        var pool = new StringBuilderPool();
        var custom = new StringBuilderPool(maxRetainedCapacity: CapacityLimit, maxCapacity: 3);

        await AssertDefaultCountAsync(StringBuilderPool.Shared.MaximumRetained, pool.MaximumRetained);
        await AssertLimitsAsync(
            StringBuilderPool.DefaultMaximumRetainedCapacity,
            StringBuilderPool.Shared.MaximumRetainedCapacity,
            pool.MaximumRetainedCapacity,
            custom.MaximumRetainedCapacity,
            custom.MaximumRetained,
            expectedCapacity: 4096);
    }

    [Test]
    public async Task DictionaryPoolReportsRetentionLimitsAsync()
    {
        var pool = new DictionaryPool<string, int>();
        var custom = new DictionaryPool<string, int>(maxRetainedCapacity: CapacityLimit, maxCapacity: 3);

        await AssertDefaultCountAsync(DictionaryPool<string, int>.Shared.MaximumRetained, pool.MaximumRetained);
        await AssertLimitsAsync(
            DictionaryPool<string, int>.DefaultMaximumRetainedCapacity,
            DictionaryPool<string, int>.Shared.MaximumRetainedCapacity,
            pool.MaximumRetainedCapacity,
            custom.MaximumRetainedCapacity,
            custom.MaximumRetained,
            expectedCapacity: 1024);
    }

    [Test]
    public async Task HashSetPoolReportsRetentionLimitsAsync()
    {
        var pool = new HashSetPool<string>();
        var custom = new HashSetPool<string>(maxRetainedCapacity: CapacityLimit, maxCapacity: 3);

        await AssertDefaultCountAsync(HashSetPool<string>.Shared.MaximumRetained, pool.MaximumRetained);
        await AssertLimitsAsync(
            HashSetPool<string>.DefaultMaximumRetainedCapacity,
            HashSetPool<string>.Shared.MaximumRetainedCapacity,
            pool.MaximumRetainedCapacity,
            custom.MaximumRetainedCapacity,
            custom.MaximumRetained,
            expectedCapacity: 1024);
    }

    private static async Task AssertDefaultCountAsync(int sharedCount, int parameterlessCount)
    {
        int expectedCount = Math.Max(32, 2 * Environment.ProcessorCount);

        await Assert.That(sharedCount).IsEqualTo(expectedCount);
        await Assert.That(parameterlessCount).IsEqualTo(expectedCount);
    }

    private static async Task AssertLimitsAsync(
        int defaultCapacity,
        int sharedCapacity,
        int parameterlessCapacity,
        int customCapacity,
        int customMaximumRetained,
        int expectedCapacity)
    {
        await Assert.That(defaultCapacity).IsEqualTo(expectedCapacity);
        await Assert.That(sharedCapacity).IsEqualTo(expectedCapacity);
        await Assert.That(parameterlessCapacity).IsEqualTo(expectedCapacity);
        await Assert.That(customCapacity).IsEqualTo(CapacityLimit);
        await Assert.That(customMaximumRetained).IsEqualTo(3);
    }

    [Test]
    public async Task ListPoolForwardsRetainedCapacityAsync()
    {
        var pool = new ListPool<int>(CapacityLimit);

        await AssertRetentionAsync<List<int>>(
            pool.MaximumRetained, pool.Rent, pool.Return, (item, size) => item.EnsureCapacity(size));
    }

    [Test]
    public async Task QueuePoolForwardsRetainedCapacityAsync()
    {
        var pool = new QueuePool<int>(CapacityLimit);

        await AssertRetentionAsync<Queue<int>>(
            pool.MaximumRetained, pool.Rent, pool.Return, (item, size) => item.EnsureCapacity(size));
    }

    [Test]
    public async Task StackPoolForwardsRetainedCapacityAsync()
    {
        var pool = new StackPool<int>(CapacityLimit);

        await AssertRetentionAsync<Stack<int>>(
            pool.MaximumRetained, pool.Rent, pool.Return, (item, size) => item.EnsureCapacity(size));
    }

    [Test]
    public async Task StringBuilderPoolForwardsRetainedCapacityAsync()
    {
        var pool = new StringBuilderPool(CapacityLimit);

        await AssertRetentionAsync<StringBuilder>(
            pool.MaximumRetained, pool.Rent, pool.Return, (item, size) => item.EnsureCapacity(size));
    }

    [Test]
    public async Task DictionaryPoolForwardsRetainedCapacityAsync()
    {
        var pool = new DictionaryPool<string, int>(CapacityLimit);

        await AssertRetentionAsync<Dictionary<string, int>>(
            pool.MaximumRetained, pool.Rent, pool.Return, (item, size) => item.EnsureCapacity(size));
        await Assert.That(pool.Comparer).IsSameReferenceAs(EqualityComparer<string>.Default);
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task DictionaryPoolForwardsComparerAndRetainedCapacityAsync(bool useCustomComparer)
    {
        StringComparer? comparer = useCustomComparer ? StringComparer.OrdinalIgnoreCase : null;
        var pool = new DictionaryPool<string, int>(comparer, CapacityLimit);
        IEqualityComparer<string> expected = useCustomComparer
            ? StringComparer.OrdinalIgnoreCase
            : EqualityComparer<string>.Default;

        await Assert.That(pool.Comparer).IsSameReferenceAs(expected);
        await AssertRetentionAsync<Dictionary<string, int>>(
            pool.MaximumRetained, pool.Rent, pool.Return, (item, size) => item.EnsureCapacity(size));
    }

    [Test]
    public async Task HashSetPoolForwardsRetainedCapacityAsync()
    {
        var pool = new HashSetPool<string>(CapacityLimit);

        await AssertRetentionAsync<HashSet<string>>(
            pool.MaximumRetained, pool.Rent, pool.Return, (item, size) => item.EnsureCapacity(size));
        await Assert.That(pool.Comparer).IsSameReferenceAs(EqualityComparer<string>.Default);
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task HashSetPoolForwardsComparerAndRetainedCapacityAsync(bool useCustomComparer)
    {
        StringComparer? comparer = useCustomComparer ? StringComparer.OrdinalIgnoreCase : null;
        var pool = new HashSetPool<string>(comparer, CapacityLimit);
        IEqualityComparer<string> expected = useCustomComparer
            ? StringComparer.OrdinalIgnoreCase
            : EqualityComparer<string>.Default;

        await Assert.That(pool.Comparer).IsSameReferenceAs(expected);
        await AssertRetentionAsync<HashSet<string>>(
            pool.MaximumRetained, pool.Rent, pool.Return, (item, size) => item.EnsureCapacity(size));
    }

    private static async Task AssertRetentionAsync<T>(
        int maximumRetained,
        Func<T> rent,
        Action<T> returnItem,
        Func<T, int, int> ensureCapacity)
        where T : class
    {
        T first = rent();
        int capacity = ensureCapacity(first, CapacityLimit);
        returnItem(first);

        T second = rent();
        ensureCapacity(second, CapacityLimit + 1);
        returnItem(second);

        T replacement = rent();
        returnItem(replacement);

        await Assert.That(maximumRetained).IsEqualTo(ObjectPool<T>.DefaultMaximumRetained);
        await Assert.That(capacity).IsEqualTo(CapacityLimit);
        await Assert.That(second).IsSameReferenceAs(first);
        await Assert.That(replacement).IsNotSameReferenceAs(second);
    }
}
