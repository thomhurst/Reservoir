namespace Reservoir.Tests;

public class CollectionCollisionTests
{
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task DictionaryClearsCollidingKeysAfterRemovalAsync(bool manualFirst)
    {
        var comparer = EqualityComparer<int>.Create((x, y) => x == y, _ => 0);
        var pool = new DictionaryPool<int, int>(comparer, maxRetainedCapacity: 64, maxCapacity: 1);

        (Dictionary<int, int> original, bool removed) = UseDictionary(manualFirst, dictionary =>
        {
            dictionary.Add(1, 10);
            dictionary.Add(2, 20);
            dictionary.Add(3, 30);
            return (dictionary, dictionary.Remove(2));
        });

        var result = UseDictionary(!manualFirst, dictionary =>
        {
            int initialCount = dictionary.Count;
            bool stale = dictionary.ContainsKey(1) || dictionary.ContainsKey(2) || dictionary.ContainsKey(3);

            dictionary.Add(1, 11);
            dictionary.Add(2, 22);
            dictionary.Add(3, 33);
            bool duplicate = dictionary.TryAdd(2, 99);

            return new
            {
                dictionary,
                dictionary.Comparer,
                initialCount,
                stale,
                duplicate,
                dictionary.Count,
                values = (dictionary[1], dictionary[2], dictionary[3])
            };
        });

        await Assert.That(removed).IsTrue();
        await Assert.That(result.dictionary).IsSameReferenceAs(original);
        await Assert.That(result.Comparer).IsSameReferenceAs(comparer);
        await Assert.That(result.initialCount).IsEqualTo(0);
        await Assert.That(result.stale).IsFalse();
        await Assert.That(result.duplicate).IsFalse();
        await Assert.That(result.Count).IsEqualTo(3);
        await Assert.That(result.values).IsEqualTo((11, 22, 33));

        T UseDictionary<T>(bool manual, Func<Dictionary<int, int>, T> use)
        {
            if (!manual)
            {
                using DictionaryPool<int, int>.Lease lease = pool.RentScoped(out Dictionary<int, int> dictionary);
                return use(dictionary);
            }

            return UseManual(pool.Rent, pool.Return, use);
        }
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task HashSetClearsCollidingKeysAfterRemovalAsync(bool manualFirst)
    {
        var comparer = EqualityComparer<int>.Create((x, y) => x == y, _ => 0);
        var pool = new HashSetPool<int>(comparer, maxRetainedCapacity: 64, maxCapacity: 1);

        (HashSet<int> original, bool removed) = UseSet(manualFirst, set =>
        {
            set.Add(1);
            set.Add(2);
            set.Add(3);
            return (set, set.Remove(2));
        });

        var result = UseSet(!manualFirst, set =>
        {
            int initialCount = set.Count;
            bool stale = set.Contains(1) || set.Contains(2) || set.Contains(3);

            bool inserted = set.Add(1) && set.Add(2) && set.Add(3);
            bool duplicate = set.Add(2);
            bool found = set.Contains(1) && set.Contains(2) && set.Contains(3);

            return new
            {
                set,
                set.Comparer,
                initialCount,
                stale,
                inserted,
                duplicate,
                found,
                set.Count
            };
        });

        await Assert.That(removed).IsTrue();
        await Assert.That(result.set).IsSameReferenceAs(original);
        await Assert.That(result.Comparer).IsSameReferenceAs(comparer);
        await Assert.That(result.initialCount).IsEqualTo(0);
        await Assert.That(result.stale).IsFalse();
        await Assert.That(result.inserted).IsTrue();
        await Assert.That(result.duplicate).IsFalse();
        await Assert.That(result.found).IsTrue();
        await Assert.That(result.Count).IsEqualTo(3);

        T UseSet<T>(bool manual, Func<HashSet<int>, T> use)
        {
            if (!manual)
            {
                using HashSetPool<int>.Lease lease = pool.RentScoped(out HashSet<int> set);
                return use(set);
            }

            return UseManual(pool.Rent, pool.Return, use);
        }
    }

    private static TResult UseManual<T, TResult>(Func<T> rent, Action<T> giveBack, Func<T, TResult> use)
    {
        T item = rent();

        try
        {
            return use(item);
        }
        finally
        {
            giveBack(item);
        }
    }
}
