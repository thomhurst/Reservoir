using System.Text;

namespace Reservoir.Tests;

public class CollectionPoolConstructorTests
{
    private const int CapacityLimit = 17;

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
