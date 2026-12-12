#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace Reservoir;

/// <summary>Provides pools of reusable <see cref="HashSet{T}"/> instances.</summary>
/// <typeparam name="T">The element type.</typeparam>
[DebuggerNonUserCode]
public sealed class HashSetPool<T>
{
    private readonly ObjectPool<HashSet<T>, Policy> _pool;

    /// <summary>Gets the default largest hash-set capacity retained by a pool.</summary>
    public const int DefaultMaximumRetainedCapacity = 1024;

    /// <summary>Gets the shared pool using the default element comparer.</summary>
    public static HashSetPool<T> Shared
    {
        get;
    } = new();

    /// <summary>Initializes a pool with default limits and element comparer.</summary>
    public HashSetPool()
        : this(null)
    {
    }

    /// <summary>Initializes a pool with default limits and a custom element comparer.</summary>
    public HashSetPool(IEqualityComparer<T>? comparer)
        : this(
            comparer,
            DefaultMaximumRetainedCapacity,
            ObjectPool<HashSet<T>, Policy>.DefaultMaximumRetained)
    {
    }

    /// <summary>Initializes a pool with a custom hash-set capacity limit.</summary>
    public HashSetPool(int maxRetainedCapacity)
        : this(null, maxRetainedCapacity)
    {
    }

    /// <summary>Initializes a pool with a custom element comparer and hash-set capacity limit.</summary>
    public HashSetPool(IEqualityComparer<T>? comparer, int maxRetainedCapacity)
        : this(
            comparer,
            maxRetainedCapacity,
            ObjectPool<HashSet<T>, Policy>.DefaultMaximumRetained)
    {
    }

    /// <summary>Initializes a pool with custom limits and the default element comparer.</summary>
    public HashSetPool(int maxRetainedCapacity, int maxCapacity)
        : this(null, maxRetainedCapacity, maxCapacity)
    {
    }

    /// <summary>Initializes a pool with a custom comparer and custom limits.</summary>
    public HashSetPool(
        IEqualityComparer<T>? comparer,
        int maxRetainedCapacity,
        int maxCapacity)
    {
#if NET8_0_OR_GREATER
        ArgumentOutOfRangeException.ThrowIfNegative(maxRetainedCapacity);
#else
        if (maxRetainedCapacity < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxRetainedCapacity),
                maxRetainedCapacity,
                null);
        }
#endif
        Comparer = comparer ?? EqualityComparer<T>.Default;
        MaximumRetainedCapacity = maxRetainedCapacity;
        _pool = new ObjectPool<HashSet<T>, Policy>(
            new Policy(Comparer, maxRetainedCapacity),
            maxCapacity);
    }

    /// <summary>Gets the comparer used by hash sets from this pool.</summary>
    public IEqualityComparer<T> Comparer
    {
        get;
    }

    /// <summary>Gets the maximum number of hash sets retained by this pool.</summary>
    public int MaximumRetained => _pool.MaximumRetained;

    /// <summary>Gets the largest hash-set capacity retained by this pool.</summary>
    public int MaximumRetainedCapacity
    {
        get;
    }

    /// <summary>Rents an empty hash set.</summary>
    public HashSet<T> Rent()
    {
        return _pool.RentWithoutLifecycle();
    }

    /// <summary>Rents an empty hash set owned by a stack-only lease.</summary>
    public Lease RentScoped()
    {
        HashSet<T> set = _pool.RentWithoutLifecycle();
        return new Lease(this, set);
    }

    /// <summary>
    /// Rents an empty hash set owned by a stack-only lease and exposes it directly.
    /// </summary>
    public Lease RentScoped(out HashSet<T> set)
    {
        set = _pool.RentWithoutLifecycle();
        return new Lease(this, set);
    }

    /// <summary>Returns a hash set, clearing it when retained and discarding it when incompatible or too large.</summary>
    public void Return(HashSet<T> set)
    {
        ThrowIfNull(set);

        if (!TryReset(set))
        {
            return;
        }

        _pool.ReturnWithoutReset(set);
    }

    private bool TryReset(HashSet<T> set)
    {
        if (Policy.Reset(set, Comparer, MaximumRetainedCapacity))
        {
            return true;
        }

        _pool.Destroy(set);
        return false;
    }

    private void ReturnScoped(HashSet<T> set)
    {
        if (TryReset(set))
        {
            _pool.ReturnWithoutReset(set);
        }
    }

    private static void ThrowIfNull(HashSet<T>? set)
    {
        if (set is null)
        {
            throw new ArgumentNullException("obj");
        }
    }

    private readonly struct Policy(
        IEqualityComparer<T> comparer,
        int maxRetainedCapacity) : IPooledObjectPolicy<HashSet<T>>
    {
        public HashSet<T> Create()
        {
            return new(comparer);
        }

        internal static bool Reset(
            HashSet<T> obj,
            IEqualityComparer<T> expectedComparer,
            int maximumRetainedCapacity)
        {
            if (!ReferenceEquals(obj.Comparer, expectedComparer))
            {
                return false;
            }

#if NETSTANDARD2_0
            if (!CollectionCapacity<HashSet<T>>.IsAvailable)
            {
                obj.Clear();
                obj.TrimExcess();
                return true;
            }

            if (CollectionCapacity<HashSet<T>>.Get(obj) > maximumRetainedCapacity)
            {
                return false;
            }

            obj.Clear();
            return true;
#else
#if NET9_0_OR_GREATER
            // Capacity inlines to the backing-array length load; EnsureCapacity(0) does not.
            if (obj.Capacity > maximumRetainedCapacity)
#else
            if (obj.EnsureCapacity(0) > maximumRetainedCapacity)
#endif
            {
                return false;
            }

            obj.Clear();
            return true;
#endif
        }

        public bool TryReset(HashSet<T> obj)
        {
            return Reset(obj, comparer, maxRetainedCapacity);
        }

        // Mirrors the interface default method; the explicit implementation keeps the constrained
        // Destroy call devirtualized instead of boxing this struct on every discarded object.
        public void Destroy(HashSet<T> obj)
        {
            if (obj is IDisposable disposable)
            {
                disposable.Dispose();
            }
        }
    }

    /// <summary>Owns a hash-set rental and returns it when disposed.</summary>
    public ref struct Lease
    {
        private readonly HashSetPool<T>? _pool;
#pragma warning disable IDE0044 // Keep TryRelease calls on the lease field free of defensive copies.
        private ScopedPoolLease<HashSet<T>> _lease;
#pragma warning restore IDE0044

        internal Lease(HashSetPool<T> pool, HashSet<T> set)
        {
            _pool = pool;
            _lease = new ScopedPoolLease<HashSet<T>>(set);
        }

        /// <summary>Gets the rented hash set while this lease owns it.</summary>
        public readonly HashSet<T> Value => _lease.Value;

        /// <summary>Returns the hash set. Repeated calls and stale copies are ignored.</summary>
        public void Dispose()
        {
            if (_lease.TryRelease(out HashSet<T> set))
            {
                _pool!.ReturnScoped(set);
            }
        }
    }
}
