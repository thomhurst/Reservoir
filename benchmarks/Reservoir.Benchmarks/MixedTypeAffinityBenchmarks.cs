using System.Runtime.CompilerServices;
using BenchmarkDotNet.Attributes;

namespace Reservoir.Benchmarks;

/// <summary>Exercises shared generic code after many closed pool types have touched thread-local storage.</summary>
[MemoryDiagnoser]
public class MixedTypeAffinityBenchmarks
{
    private readonly List<IDisposable> _pools = [];
    private Action[] _operations = [];

    [Params(32, 4096)]
    public int Capacity
    {
        get; set;
    }

    [GlobalSetup]
    public void Setup()
    {
        _operations =
        [
            Create<byte>(), Create<sbyte>(), Create<short>(), Create<ushort>(),
            Create<int>(), Create<uint>(), Create<long>(), Create<ulong>(),
            Create<float>(), Create<double>(), Create<decimal>(), Create<char>(),
            Create<bool>(), Create<Guid>(), Create<DateTime>(), Create<TimeSpan>(),
        ];

        RentReturn();
    }

    [Benchmark(OperationsPerInvoke = 16)]
    public void RentReturn()
    {
        foreach (Action operation in _operations)
        {
            operation();
        }
    }

    private Action Create<T>()
    {
        var pool = new ObjectPool<Payload<List<T>>, Policy<List<T>>>(Capacity);
        _pools.Add(pool);
        return () => RentReturnOne(pool);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void RentReturnOne<T>(ObjectPool<Payload<T>, Policy<T>> pool)
    {
        pool.Return(pool.Rent());
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        foreach (IDisposable pool in _pools)
        {
            pool.Dispose();
        }

        _pools.Clear();
    }

    private sealed class Payload<T>;

    private readonly struct Policy<T> : IPooledObjectPolicy<Payload<T>>
    {
        public Payload<T> Create()
        {
            return new();
        }

        public bool TryReset(Payload<T> obj)
        {
            return true;
        }
    }
}
