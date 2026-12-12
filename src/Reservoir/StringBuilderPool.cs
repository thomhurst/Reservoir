#nullable enable

using System;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;

namespace Reservoir;

/// <summary>Provides pools of reusable <see cref="StringBuilder"/> instances.</summary>
[DebuggerNonUserCode]
public sealed class StringBuilderPool
{
    private readonly ObjectPool<StringBuilder, Policy> _pool;

    /// <summary>Gets the default largest builder capacity retained by a pool.</summary>
    public const int DefaultMaximumRetainedCapacity = 4096;

    /// <summary>Gets the shared pool.</summary>
    public static StringBuilderPool Shared
    {
        get;
    } = new();

    /// <summary>Initializes a pool with default limits.</summary>
    public StringBuilderPool()
        : this(
            DefaultMaximumRetainedCapacity,
            ObjectPool<StringBuilder, Policy>.DefaultMaximumRetained)
    {
    }

    /// <summary>Initializes a pool with a custom maximum retained builder capacity.</summary>
    public StringBuilderPool(int maxRetainedCapacity)
        : this(maxRetainedCapacity, ObjectPool<StringBuilder, Policy>.DefaultMaximumRetained)
    {
    }

    /// <summary>Initializes a pool with custom item and builder capacity limits.</summary>
    public StringBuilderPool(int maxRetainedCapacity, int maxCapacity)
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
        _pool = new ObjectPool<StringBuilder, Policy>(new Policy(maxRetainedCapacity), maxCapacity);
    }

    /// <summary>Gets the maximum number of builders retained by this pool.</summary>
    public int MaximumRetained => _pool.MaximumRetained;

    /// <summary>Gets the largest builder capacity retained by this pool.</summary>
    public int MaximumRetainedCapacity
    {
        get;
    }

    /// <summary>Rents an empty string builder.</summary>
    public StringBuilder Rent()
    {
        return _pool.RentWithoutLifecycle();
    }

    /// <summary>Rents an empty builder owned by a stack-only lease.</summary>
    public Lease RentScoped()
    {
        StringBuilder builder = _pool.RentWithoutLifecycle();
        return new Lease(this, builder);
    }

    /// <summary>
    /// Rents an empty builder owned by a stack-only lease and exposes it directly.
    /// </summary>
    public Lease RentScoped(out StringBuilder builder)
    {
        builder = _pool.RentWithoutLifecycle();
        return new Lease(this, builder);
    }

    /// <summary>Returns a builder, clearing it when retained and discarding it when incompatible or too large.</summary>
    public void Return(StringBuilder builder)
    {
        ThrowIfNull(builder);

        if (!TryReset(builder))
        {
            return;
        }

        _pool.ReturnWithoutReset(builder);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool TryReset(StringBuilder builder)
    {
        if (Policy.Reset(builder, MaximumRetainedCapacity))
        {
            return true;
        }

        _pool.Destroy(builder);
        return false;
    }

    private void ReturnScoped(StringBuilder builder)
    {
        if (TryReset(builder))
        {
            _pool.ReturnWithoutReset(builder);
        }
    }

    private static void ThrowIfNull(StringBuilder? builder)
    {
        if (builder is null)
        {
            throw new ArgumentNullException("obj");
        }
    }

    private readonly struct Policy(int maxRetainedCapacity) : IPooledObjectPolicy<StringBuilder>
    {
        public StringBuilder Create()
        {
            return new();
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static bool Reset(StringBuilder obj, int maximumRetainedCapacity)
        {
            if (obj.MaxCapacity != int.MaxValue
                || obj.Capacity > maximumRetainedCapacity)
            {
                return false;
            }

#if NET8_0_OR_GREATER
            // Clear always calls the Length setter out of line; skip it for builders that are already empty.
            if (obj.Length != 0)
            {
                obj.Length = 0;
            }
#else
            obj.Clear();
#endif
            return true;
        }

        public bool TryReset(StringBuilder obj)
        {
            return Reset(obj, maxRetainedCapacity);
        }

        // StringBuilder is sealed and never IDisposable, so the interface default method is a
        // no-op for it; the explicit implementation keeps the constrained Destroy call
        // devirtualized instead of boxing this struct on every discarded object.
        public void Destroy(StringBuilder obj)
        {
        }
    }

    /// <summary>Owns a builder rental and returns it when disposed.</summary>
    public ref struct Lease
    {
        private readonly StringBuilderPool? _pool;
#pragma warning disable IDE0044 // Keep TryRelease calls on the lease field free of defensive copies.
        private ScopedPoolLease<StringBuilder> _lease;
#pragma warning restore IDE0044

        internal Lease(
            StringBuilderPool pool,
            StringBuilder builder)
        {
            _pool = pool;
            _lease = new ScopedPoolLease<StringBuilder>(builder);
        }

        /// <summary>Gets the rented builder while this lease owns it.</summary>
        public readonly StringBuilder Value => _lease.Value;

        /// <summary>Returns the builder. Repeated calls and stale copies are ignored.</summary>
        public void Dispose()
        {
            if (_lease.TryRelease(out StringBuilder builder))
            {
                _pool!.ReturnScoped(builder);
            }
        }
    }
}
