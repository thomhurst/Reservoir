using System.Runtime.CompilerServices;
using BenchmarkDotNet.Attributes;

namespace Reservoir.Benchmarks;

/// <summary>Models recursive callers holding one rental at each level of a synchronous traversal.</summary>
[MemoryDiagnoser]
public class NestedScopedPoolBenchmarks
{
    private readonly ObjectPool<Payload, Policy> _pool = new(maxCapacity: 64);
    private readonly ListPool<int> _lists = new(maxRetainedCapacity: 16, maxCapacity: 64);

    [Params(1, 2, 8, 32, 64)]
    public int Depth
    {
        get; set;
    }

    [GlobalSetup]
    public void Warm()
    {
        _ = ObjectScopes();
        _ = ListScopes();
        _ = MixedScopes();
    }

    [Benchmark]
    public int ObjectScopes()
    {
        return RentObjects(Depth);
    }

    [Benchmark]
    public int ListScopes()
    {
        return RentLists(Depth);
    }

    // Alternates two pooled types at each level, so nested scopes of different types share the
    // thread's scoped lease states.
    [Benchmark]
    public int MixedScopes()
    {
        return RentMixed(Depth);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private int RentObjects(int depth)
    {
        using PooledLease<Payload, Policy> lease = _pool.RentScoped(out Payload item);
        item.Value = depth;
        return depth == 1 ? item.Value : RentObjects(depth - 1) + item.Value;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private int RentLists(int depth)
    {
        using ListPool<int>.Lease lease = _lists.RentScoped(out List<int> item);
        item.Add(depth);
        return depth == 1 ? item[0] : RentLists(depth - 1) + item[0];
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private int RentMixed(int depth)
    {
        if ((depth & 1) == 0)
        {
            using ListPool<int>.Lease list = _lists.RentScoped(out List<int> items);
            items.Add(depth);
            return RentMixed(depth - 1) + items[0];
        }

        using PooledLease<Payload, Policy> lease = _pool.RentScoped(out Payload item);
        item.Value = depth;
        return depth == 1 ? item.Value : RentMixed(depth - 1) + item.Value;
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        _pool.Dispose();
    }

    public sealed class Payload
    {
        public int Value;
    }

    public readonly struct Policy : IPooledObjectPolicy<Payload>, INonThrowingResetPolicy
    {
        public Payload Create()
        {
            return new();
        }

        public bool TryReset(Payload obj)
        {
            obj.Value = 0;
            return true;
        }
    }
}
