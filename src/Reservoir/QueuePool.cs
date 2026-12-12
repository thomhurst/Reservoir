#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace Reservoir;

/// <summary>Provides pools of reusable <see cref="Queue{T}"/> instances.</summary>
/// <typeparam name="T">The element type.</typeparam>
[DebuggerNonUserCode]
public sealed class QueuePool<T>
{
    private readonly ObjectPool<Queue<T>, Policy> _pool;

    /// <summary>Gets the default largest queue capacity retained by a pool.</summary>
    public const int DefaultMaximumRetainedCapacity = 1024;

    /// <summary>Gets the shared pool.</summary>
    public static QueuePool<T> Shared
    {
        get;
    } = new();

    /// <summary>Initializes a pool with default limits.</summary>
    public QueuePool()
        : this(DefaultMaximumRetainedCapacity, ObjectPool<Queue<T>, Policy>.DefaultMaximumRetained)
    {
    }

    /// <summary>Initializes a pool with a custom maximum retained queue capacity.</summary>
    public QueuePool(int maxRetainedCapacity)
        : this(maxRetainedCapacity, ObjectPool<Queue<T>, Policy>.DefaultMaximumRetained)
    {
    }

    /// <summary>Initializes a pool with custom item and queue capacity limits.</summary>
    public QueuePool(int maxRetainedCapacity, int maxCapacity)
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
        MaximumRetainedCapacity = maxRetainedCapacity;
        _pool = new ObjectPool<Queue<T>, Policy>(new Policy(maxRetainedCapacity), maxCapacity);
    }

    /// <summary>Gets the maximum number of queues retained by this pool.</summary>
    public int MaximumRetained => _pool.MaximumRetained;

    /// <summary>Gets the largest queue capacity retained by this pool.</summary>
    public int MaximumRetainedCapacity
    {
        get;
    }

    /// <summary>Rents an empty queue.</summary>
    public Queue<T> Rent()
    {
        return _pool.RentWithoutLifecycle();
    }

    /// <summary>Rents an empty queue owned by a stack-only lease.</summary>
    public Lease RentScoped()
    {
        Queue<T> queue = _pool.RentWithoutLifecycle();
        return new Lease(this, queue);
    }

    /// <summary>
    /// Rents an empty queue owned by a stack-only lease and exposes it directly.
    /// </summary>
    public Lease RentScoped(out Queue<T> queue)
    {
        queue = _pool.RentWithoutLifecycle();
        return new Lease(this, queue);
    }

    /// <summary>Returns a queue, clearing it when retained and discarding it when too large.</summary>
    public void Return(Queue<T> queue)
    {
        ThrowIfNull(queue);

        if (!TryReset(queue))
        {
            return;
        }

        _pool.ReturnWithoutReset(queue);
    }

    private bool TryReset(Queue<T> queue)
    {
        if (Policy.Reset(queue, MaximumRetainedCapacity))
        {
            return true;
        }

        _pool.Destroy(queue);
        return false;
    }

    private void ReturnScoped(Queue<T> queue)
    {
        if (TryReset(queue))
        {
            _pool.ReturnWithoutReset(queue);
        }
    }

    private static void ThrowIfNull(Queue<T>? queue)
    {
        if (queue is null)
        {
            throw new ArgumentNullException("obj");
        }
    }

    private readonly struct Policy(int maxRetainedCapacity) : IPooledObjectPolicy<Queue<T>>
    {
        public Queue<T> Create()
        {
            return [];
        }

        internal static bool Reset(Queue<T> obj, int maximumRetainedCapacity)
        {
#if NETSTANDARD2_0
            if (!CollectionCapacity<Queue<T>>.IsAvailable)
            {
                obj.Clear();
                obj.TrimExcess();
                return true;
            }

            if (CollectionCapacity<Queue<T>>.Get(obj) > maximumRetainedCapacity)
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

        public bool TryReset(Queue<T> obj)
        {
            return Reset(obj, maxRetainedCapacity);
        }

        // Mirrors the interface default method; the explicit implementation keeps the constrained
        // Destroy call devirtualized instead of boxing this struct on every discarded object.
        public void Destroy(Queue<T> obj)
        {
            if (obj is IDisposable disposable)
            {
                disposable.Dispose();
            }
        }
    }

    /// <summary>Owns a queue rental and returns it when disposed.</summary>
    public ref struct Lease
    {
        private readonly QueuePool<T>? _pool;
#pragma warning disable IDE0044 // Keep TryRelease calls on the lease field free of defensive copies.
        private ScopedPoolLease<Queue<T>> _lease;
#pragma warning restore IDE0044

        internal Lease(
            QueuePool<T> pool,
            Queue<T> queue)
        {
            _pool = pool;
            _lease = new ScopedPoolLease<Queue<T>>(queue);
        }

        /// <summary>Gets the rented queue while this lease owns it.</summary>
        public readonly Queue<T> Value => _lease.Value;

        /// <summary>Returns the queue. Repeated calls and stale copies are ignored.</summary>
        public void Dispose()
        {
            if (_lease.TryRelease(out Queue<T> queue))
            {
                _pool!.ReturnScoped(queue);
            }
        }
    }
}
