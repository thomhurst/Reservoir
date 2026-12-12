#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace Reservoir;

/// <summary>Provides pools of reusable <see cref="Stack{T}"/> instances.</summary>
/// <typeparam name="T">The element type.</typeparam>
[DebuggerNonUserCode]
public sealed class StackPool<T>
{
    private readonly ObjectPool<Stack<T>, Policy> _pool;

    /// <summary>Gets the default largest stack capacity retained by a pool.</summary>
    public const int DefaultMaximumRetainedCapacity = 1024;

    /// <summary>Gets the shared pool.</summary>
    public static StackPool<T> Shared
    {
        get;
    } = new();

    /// <summary>Initializes a pool with default limits.</summary>
    public StackPool()
        : this(DefaultMaximumRetainedCapacity, ObjectPool<Stack<T>, Policy>.DefaultMaximumRetained)
    {
    }

    /// <summary>Initializes a pool with a custom maximum retained stack capacity.</summary>
    public StackPool(int maxRetainedCapacity)
        : this(maxRetainedCapacity, ObjectPool<Stack<T>, Policy>.DefaultMaximumRetained)
    {
    }

    /// <summary>Initializes a pool with custom item and stack capacity limits.</summary>
    public StackPool(int maxRetainedCapacity, int maxCapacity)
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
        _pool = new ObjectPool<Stack<T>, Policy>(new Policy(maxRetainedCapacity), maxCapacity);
    }

    /// <summary>Gets the maximum number of stacks retained by this pool.</summary>
    public int MaximumRetained => _pool.MaximumRetained;

    /// <summary>Gets the largest stack capacity retained by this pool.</summary>
    public int MaximumRetainedCapacity
    {
        get;
    }

    /// <summary>Rents an empty stack.</summary>
    public Stack<T> Rent()
    {
        return _pool.RentWithoutLifecycle();
    }

    /// <summary>Rents an empty stack owned by a stack-only lease.</summary>
    public Lease RentScoped()
    {
        Stack<T> stack = _pool.RentWithoutLifecycle();
        return new Lease(this, stack);
    }

    /// <summary>
    /// Rents an empty stack owned by a stack-only lease and exposes it directly.
    /// </summary>
    public Lease RentScoped(out Stack<T> stack)
    {
        stack = _pool.RentWithoutLifecycle();
        return new Lease(this, stack);
    }

    /// <summary>Returns a stack, clearing it when retained and discarding it when too large.</summary>
    public void Return(Stack<T> stack)
    {
        ThrowIfNull(stack);

        if (!TryReset(stack))
        {
            return;
        }

        _pool.ReturnWithoutReset(stack);
    }

    private bool TryReset(Stack<T> stack)
    {
        if (Policy.Reset(stack, MaximumRetainedCapacity))
        {
            return true;
        }

        _pool.Destroy(stack);
        return false;
    }

    private void ReturnScoped(Stack<T> stack)
    {
        if (TryReset(stack))
        {
            _pool.ReturnWithoutReset(stack);
        }
    }

    private static void ThrowIfNull(Stack<T>? stack)
    {
        if (stack is null)
        {
            throw new ArgumentNullException("obj");
        }
    }

    private readonly struct Policy(int maxRetainedCapacity) : IPooledObjectPolicy<Stack<T>>
    {
        public Stack<T> Create()
        {
            return [];
        }

        internal static bool Reset(Stack<T> obj, int maximumRetainedCapacity)
        {
#if NETSTANDARD2_0
            if (!CollectionCapacity<Stack<T>>.IsAvailable)
            {
                obj.Clear();
                obj.TrimExcess();
                return true;
            }

            if (CollectionCapacity<Stack<T>>.Get(obj) > maximumRetainedCapacity)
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

        public bool TryReset(Stack<T> obj)
        {
            return Reset(obj, maxRetainedCapacity);
        }

        // Mirrors the interface default method; the explicit implementation keeps the constrained
        // Destroy call devirtualized instead of boxing this struct on every discarded object.
        public void Destroy(Stack<T> obj)
        {
            if (obj is IDisposable disposable)
            {
                disposable.Dispose();
            }
        }
    }

    /// <summary>Owns a stack rental and returns it when disposed.</summary>
    public ref struct Lease
    {
        private readonly StackPool<T>? _pool;
#pragma warning disable IDE0044 // Keep TryRelease calls on the lease field free of defensive copies.
        private ScopedPoolLease<Stack<T>> _lease;
#pragma warning restore IDE0044

        internal Lease(
            StackPool<T> pool,
            Stack<T> stack)
        {
            _pool = pool;
            _lease = new ScopedPoolLease<Stack<T>>(stack);
        }

        /// <summary>Gets the rented stack while this lease owns it.</summary>
        public readonly Stack<T> Value => _lease.Value;

        /// <summary>Returns the stack. Repeated calls and stale copies are ignored.</summary>
        public void Dispose()
        {
            if (_lease.TryRelease(out Stack<T> stack))
            {
                _pool!.ReturnScoped(stack);
            }
        }
    }
}
