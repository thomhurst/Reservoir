#nullable enable

using System;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
#if NET5_0_OR_GREATER
using System.Runtime.InteropServices;
#endif
using System.Threading;

namespace Reservoir;

/// <summary>
/// A thread-safe object pool specialized for a struct policy, with bounded shared retention.
/// </summary>
/// <typeparam name="T">The reference type stored by the pool.</typeparam>
/// <typeparam name="TPolicy">The policy used to create, reset, and destroy objects.</typeparam>
[DebuggerNonUserCode]
public sealed class ObjectPool<T, TPolicy> : IDisposable
    where T : class
    where TPolicy : struct, IPooledObjectPolicy<T>
{
    // One logical slot per 64-byte cache line on 64-bit runtimes.
    private const int CacheLineSlotStride = 8;
    // The first slot starts one stride in so that no slot shares a cache line with the array
    // header, whose length every bounds check reads.
    private const int FirstSlotOffset = CacheLineSlotStride;
    // Bound the cache-line store to 4 KiB plus the header line and a 64-slot worst-case scan.
    private const int MaximumCacheLineSlotCapacity = 64;
    private const uint StripeHashMultiplier = 2_654_435_769u;

    // Cache only scalar affinity; retained objects remain enumerable in the shared array.
    // Holds the thread's already-mixed ordinal so the hot paths do no multiply between the
    // thread-static load and the slot's interlocked operation. Ordinals start at one and the
    // multiplier is odd, so a mixed value is never zero and zero marks an unassigned thread.
    [ThreadStatic]
    private static uint s_threadStripe;

    private static int s_nextThreadStripe;

    private readonly ObjectWrapper[] _items;
    private readonly int _indexMask;
#if NET10_0_OR_GREATER
    private readonly bool _skipReset;
#endif
    private readonly StripedObjectStore<T>? _largeStore;
#pragma warning disable IDE0044 // Constrained calls can mutate the stored policy.
    private TPolicy _policy;
#pragma warning restore IDE0044
    private int _isDisposed;

    /// <summary>Initializes a pool with the default policy value and capacity.</summary>
    public ObjectPool()
        : this(default, DefaultMaximumRetained)
    {
    }

    /// <summary>Initializes a pool with the default policy value.</summary>
    public ObjectPool(int maxCapacity)
        : this(default, maxCapacity)
    {
    }

    /// <summary>Initializes a pool with the supplied policy and default capacity.</summary>
    public ObjectPool(TPolicy policy)
        : this(policy, DefaultMaximumRetained)
    {
    }

    /// <summary>Initializes a pool with the supplied policy and capacity.</summary>
    /// <remarks>Idle objects are retained only up to <see cref="MaximumRetained"/>.</remarks>
    public ObjectPool(TPolicy policy, int maxCapacity)
    {
#if NET8_0_OR_GREATER
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxCapacity);
#else
        if (maxCapacity <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxCapacity), maxCapacity, null);
        }
#endif

        _policy = policy;
        MaximumRetained = maxCapacity;
#if NET8_0_OR_GREATER
        _indexMask = BitOperations.IsPow2((uint)maxCapacity) ? maxCapacity - 1 : -1;
#else
        _indexMask = (maxCapacity & (maxCapacity - 1)) == 0 ? maxCapacity - 1 : -1;
#endif
        if (maxCapacity <= MaximumCacheLineSlotCapacity)
        {
            _items = new ObjectWrapper[checked(FirstSlotOffset + maxCapacity * CacheLineSlotStride)];
        }
        else
        {
            _items = Array.Empty<ObjectWrapper>();
            _largeStore = new StripedObjectStore<T>(maxCapacity);
        }
    }

#if NET10_0_OR_GREATER
    // Factory-backed pools have no reset callback. Preserve lifecycle checks while avoiding
    // the guarded reset call on every return, including returns carried by scoped leases.
    internal ObjectPool(TPolicy policy, int maxCapacity, bool skipReset)
        : this(policy, maxCapacity)
    {
        _skipReset = skipReset;
    }
#endif

    /// <summary>Gets the default maximum number of objects retained by the shared tier.</summary>
    public static int DefaultMaximumRetained => Math.Max(32, 2 * Environment.ProcessorCount);

    /// <summary>Gets the maximum number of objects retained by the bounded shared tier.</summary>
    public int MaximumRetained
    {
        get;
    }

    /// <summary>Rents an object, creating one when no retained object is available.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public T Rent()
    {
        ThrowIfDisposed();

        T rented = RentWithoutLifecycle();

        if (Volatile.Read(ref _isDisposed) == 0)
        {
            return rented;
        }

        DisposeItem(rented);
        return ThrowDisposed();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal T RentWithoutLifecycle()
    {
        StripedObjectStore<T>? largeStore = _largeStore;
        if (largeStore is null)
        {
            int startIndex = GetStartIndex();
            ref T? startSlot = ref GetHotSlot(startIndex);
            T? observed = Volatile.Read(ref startSlot);
            // A failed CAS is a permitted pool miss; RentSlow scans the remaining slots.
            if (observed is not null
                && ReferenceEquals(
                    Interlocked.CompareExchange(ref startSlot, null, observed),
                    observed))
            {
                return observed;
            }

            return RentSlow(startIndex);
        }

        // Only the large path takes an address-exposed out local, so the small path's rented
        // object stays in a register instead of round-tripping through the stack.
        return largeStore.TryPop(out T? item) ? item! : CreateItem();
    }

    /// <summary>Rents an object owned by a stack-only lease.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public PooledLease<T, TPolicy> RentScoped()
    {
        return new(this, RentScopedValue());
    }

    /// <summary>Rents an object owned by a stack-only lease and also exposes the object directly.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public PooledLease<T, TPolicy> RentScoped(out T value)
    {
        value = RentScopedValue();
        return new PooledLease<T, TPolicy>(this, value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal T RentScopedValue()
    {
        ThrowIfDisposed();
        T value = RentWithoutLifecycle();
        if (Volatile.Read(ref _isDisposed) == 0)
        {
            return value;
        }

        DisposeItem(value);
        return ThrowDisposed();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void ReturnScoped(T value)
    {
        if (Volatile.Read(ref _isDisposed) != 0)
        {
            DisposeItem(value);
            return;
        }

        if (!TryResetItem(value))
        {
            DisposeItem(value);
            return;
        }

        ReturnWithoutReset(value);
        ClearIfDisposed();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private T RentSlow(int startIndex)
    {
        ObjectWrapper[] items = _items;
        // SmallPoolScanCursor holds the physical index of this thread's last slow-path hit. Slow
        // returns fill upward from it and slow rents drain downward from it, so a burst that rents
        // or returns many objects in a row probes O(1) slots instead of rescanning from home.
        int begin = SmallPoolScanCursor.Value;
        int stop;
        if (begin >= FirstSlotOffset && begin < items.Length)
        {
            stop = begin;
        }
        else
        {
            // With no cursor for this pool, skip home: the fast path already tried it.
            stop = FirstSlotOffset + startIndex * CacheLineSlotStride;
            begin = stop - CacheLineSlotStride;
        }

        // Scan downward in two contiguous ranges, from begin to the first slot and then from
        // the last slot down to stop, so wrap arithmetic stays off empty slots.
#if NET5_0_OR_GREATER
        // Step slot references directly. Indexed loops are cloned by the JIT and recompute each
        // slot address with a bounds check. Both loops only step down to index 0 or to stop, so
        // no reference ever points outside the array.
        ref ObjectWrapper data = ref MemoryMarshal.GetArrayDataReference(items);
        ref ObjectWrapper first = ref Unsafe.Add(ref data, FirstSlotOffset);
        for (ref ObjectWrapper slot = ref Unsafe.Add(ref data, begin);
            !Unsafe.IsAddressLessThan(ref slot, ref first);
            slot = ref Unsafe.Subtract(ref slot, CacheLineSlotStride))
        {
            T? item = Volatile.Read(ref slot.Element);
            if (item is not null
                && ReferenceEquals(
                    Interlocked.CompareExchange(ref slot.Element, null, item),
                    item))
            {
                SmallPoolScanCursor.Value = GetIndex(ref data, ref slot);
                return item;
            }
        }

        ref ObjectWrapper stopSlot = ref Unsafe.Add(ref data, stop);
        for (ref ObjectWrapper slot = ref Unsafe.Add(ref data, items.Length - CacheLineSlotStride);
            Unsafe.IsAddressGreaterThan(ref slot, ref stopSlot);
            slot = ref Unsafe.Subtract(ref slot, CacheLineSlotStride))
        {
            T? item = Volatile.Read(ref slot.Element);
            if (item is not null
                && ReferenceEquals(
                    Interlocked.CompareExchange(ref slot.Element, null, item),
                    item))
            {
                SmallPoolScanCursor.Value = GetIndex(ref data, ref slot);
                return item;
            }
        }
#else
        for (int index = begin; index >= FirstSlotOffset; index -= CacheLineSlotStride)
        {
            ref T? slot = ref items[index].Element;
            T? item = Volatile.Read(ref slot);
            if (item is not null
                && ReferenceEquals(
                    Interlocked.CompareExchange(ref slot, null, item),
                    item))
            {
                SmallPoolScanCursor.Value = index;
                return item;
            }
        }

        for (int index = items.Length - CacheLineSlotStride; index > stop; index -= CacheLineSlotStride)
        {
            ref T? slot = ref items[index].Element;
            T? item = Volatile.Read(ref slot);
            if (item is not null
                && ReferenceEquals(
                    Interlocked.CompareExchange(ref slot, null, item),
                    item))
            {
                SmallPoolScanCursor.Value = index;
                return item;
            }
        }
#endif

        return CreateItem();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private T CreateItem()
    {
        return _policy.Create()
                ?? throw new InvalidOperationException("The pool policy returned null from Create().");
    }

    /// <summary>Resets and returns an object. Objects exceeding capacity are discarded.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Return(T obj)
    {
#if NET6_0_OR_GREATER
        ArgumentNullException.ThrowIfNull(obj);
#else
        if (obj is null)
        {
            throw new ArgumentNullException(nameof(obj));
        }
#endif

        if (Volatile.Read(ref _isDisposed) != 0)
        {
            DisposeItem(obj);
            return;
        }

        if (!TryResetItem(obj))
        {
            DisposeItem(obj);
            return;
        }

        ReturnWithoutReset(obj);
        ClearIfDisposed();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool TryResetItem(T obj)
    {
#if NET10_0_OR_GREATER
        // Only the runtime adapter can use factory mode. Other struct policies fold this
        // type test away and keep their existing return path without another field read.
        if (typeof(TPolicy) == typeof(ObjectPool<T>.PolicyAdapter) && _skipReset)
        {
            return true;
        }
#endif

        // The cached type test folds to a constant per instantiation, so marked policies reset
        // inline while unmarked policies keep the out-of-line destroy-on-throw wrapper.
        if (ResetPolicyTraits<TPolicy>.IsNonThrowing)
        {
            return _policy.TryReset(obj);
        }

        return TryResetItemGuarded(obj);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private bool TryResetItemGuarded(T obj)
    {
        try
        {
            return _policy.TryReset(obj);
        }
        catch (Exception resetException)
        {
            try
            {
                DisposeItem(obj);
            }
            catch (Exception destroyException)
            {
                throw CreateResetDestroyException(resetException, destroyException);
            }

            throw;
        }
    }

    // Exception construction needs scratch registers even when the handler never runs.
    // Keep those allocations out of the guarded reset method's normal stack frame.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static AggregateException CreateResetDestroyException(Exception resetException, Exception destroyException)
    {
        return new("Reset and destruction both failed.", resetException, destroyException);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void ReturnWithoutReset(T obj)
    {
        StripedObjectStore<T>? largeStore = _largeStore;
        if (largeStore is not null)
        {
            if (!largeStore.TryPush(obj))
            {
                DisposeItem(obj);
            }

            return;
        }

        int startIndex = GetStartIndex();
        ref T? startSlot = ref GetHotSlot(startIndex);
        T? displaced = Interlocked.Exchange(ref startSlot, obj);
        if (displaced is null)
        {
            return;
        }

        ReturnSlow(obj, displaced, startIndex);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void ReturnWithoutResetWithLifecycle(T obj)
    {
        if (Volatile.Read(ref _isDisposed) != 0)
        {
            DisposeItem(obj);
            return;
        }

        ReturnWithoutReset(obj);
        ClearIfDisposed();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void Destroy(T obj)
    {
        DisposeItem(obj);
    }

    /// <summary>
    /// Removes all retained objects and passes each to the policy's
    /// <see cref="IPooledObjectPolicy{T}.Destroy(T)"/> method.
    /// The pool remains usable.
    /// </summary>
    public void Clear()
    {
        Exception? firstException = null;
        StripedObjectStore<T>? largeStore = _largeStore;
        if (largeStore is not null)
        {
            while (largeStore.TryPop(out T? item))
            {
                DisposeRetained(item, ref firstException);
            }

            if (firstException is not null)
            {
                ExceptionDispatchInfo.Capture(firstException).Throw();
            }

            return;
        }

#if NET8_0
        if (MaximumRetained == 1)
        {
            ref T? slot = ref GetSlot(0);
            if (Volatile.Read(ref slot) is not null)
            {
                DisposeRetained(Interlocked.Exchange(ref slot, null), ref firstException);
            }
        }
        else
        {
            ClearSmallStore(ref firstException);
        }
#else
        for (int i = 0; i < MaximumRetained; i++)
        {
            ref T? slot = ref GetSlot(i);
            if (Volatile.Read(ref slot) is not null)
            {
                DisposeRetained(
                    Interlocked.Exchange(ref slot, null),
                    ref firstException);
            }
        }
#endif

        if (firstException is not null)
        {
            ExceptionDispatchInfo.Capture(firstException).Throw();
        }
    }

#if NET8_0
    [MethodImpl(MethodImplOptions.NoInlining)]
    private void ClearSmallStore(ref Exception? firstException)
    {
        ObjectWrapper[] items = _items;
        for (int i = FirstSlotOffset; i < items.Length; i += CacheLineSlotStride)
        {
            ref T? slot = ref items[i].Element;
            if (Volatile.Read(ref slot) is not null)
            {
                DisposeRetained(Interlocked.Exchange(ref slot, null), ref firstException);
            }
        }
    }
#endif

    /// <summary>
    /// Permanently closes the pool and passes all retained objects to the policy's
    /// <see cref="IPooledObjectPolicy{T}.Destroy(T)"/> method. The pool also passes
    /// objects returned after disposal to this method.
    /// </summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _isDisposed, 1) == 0)
        {
            Clear();
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void ReturnSlow(T returned, T displaced, int startIndex)
    {
        ObjectWrapper[] items = _items;
        int begin = SmallPoolScanCursor.Value;
        int stop;
        if (begin >= FirstSlotOffset && begin < items.Length)
        {
            stop = begin;
        }
        else
        {
            // With no cursor, scan exactly as before the cursor existed: from home's neighbor,
            // wrapping to the slot before home. Threads that only return into a full pool never
            // write the cursor, so they keep that probe order.
            stop = FirstSlotOffset + startIndex * CacheLineSlotStride;
            begin = stop + CacheLineSlotStride;
        }

        // Scan upward in two contiguous ranges, mirroring RentSlow.
#if NET5_0_OR_GREATER
        ref ObjectWrapper data = ref MemoryMarshal.GetArrayDataReference(items);
        if (begin < items.Length)
        {
            // Test for the last slot before stepping, so no reference points past the array.
            ref ObjectWrapper last = ref Unsafe.Add(ref data, items.Length - CacheLineSlotStride);
            ref ObjectWrapper slot = ref Unsafe.Add(ref data, begin);
            while (true)
            {
                if (TryFill(ref slot.Element, displaced))
                {
                    SmallPoolScanCursor.Value = GetIndex(ref data, ref slot);
                    return;
                }

                if (Unsafe.AreSame(ref slot, ref last))
                {
                    break;
                }

                slot = ref Unsafe.Add(ref slot, CacheLineSlotStride);
            }
        }

        ref ObjectWrapper stopSlot = ref Unsafe.Add(ref data, stop);
        for (ref ObjectWrapper slot = ref Unsafe.Add(ref data, FirstSlotOffset);
            Unsafe.IsAddressLessThan(ref slot, ref stopSlot);
            slot = ref Unsafe.Add(ref slot, CacheLineSlotStride))
        {
            if (TryFill(ref slot.Element, displaced))
            {
                SmallPoolScanCursor.Value = GetIndex(ref data, ref slot);
                return;
            }
        }
#else
        for (int index = begin; index < items.Length; index += CacheLineSlotStride)
        {
            if (TryFill(ref items[index].Element, displaced))
            {
                SmallPoolScanCursor.Value = index;
                return;
            }
        }

        for (int index = FirstSlotOffset; index < stop; index += CacheLineSlotStride)
        {
            if (TryFill(ref items[index].Element, displaced))
            {
                SmallPoolScanCursor.Value = index;
                return;
            }
        }
#endif

        // Preserve full-pool semantics: discard the newly returned object when
        // it has not already been rented or displaced by another thread.
        T? observed = Interlocked.CompareExchange(
            ref GetSlot(startIndex),
            displaced,
            returned);
        DisposeItem(ReferenceEquals(observed, returned) ? returned : displaced);
    }

    // Occupied slots cost a shared read, preserving read-before-CAS under contention.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryFill(ref T? slot, T value)
    {
        return Volatile.Read(ref slot) is null
            && Interlocked.CompareExchange(ref slot, value, null) is null;
    }

#if NET5_0_OR_GREATER
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int GetIndex(ref ObjectWrapper data, ref ObjectWrapper slot)
    {
        return (int)((nuint)Unsafe.ByteOffset(ref data, ref slot) / (nuint)Unsafe.SizeOf<ObjectWrapper>());
    }

#endif
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int GetStartIndex()
    {
        uint mixedStripe = s_threadStripe;
        if (mixedStripe == 0)
        {
            mixedStripe = AssignThreadStripe();
        }

        return GetAffinityIndexFromMixed(mixedStripe);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static uint AssignThreadStripe()
    {
        uint ordinal;
        do
        {
            ordinal = unchecked((uint)Interlocked.Increment(ref s_nextThreadStripe));
        }
        while (ordinal == 0);

        uint mixedStripe = MixStripe(ordinal);
        s_threadStripe = mixedStripe;
        return mixedStripe;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static uint MixStripe(uint ordinal)
    {
        return unchecked(ordinal * StripeHashMultiplier);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal int GetAffinityIndex(uint ordinal)
    {
        return GetAffinityIndexFromMixed(MixStripe(ordinal));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int GetAffinityIndexFromMixed(uint mixedStripe)
    {
        // Preserve masking for powers of two; scale other hashes without integer division.
        return _indexMask >= 0
            ? (int)(mixedStripe & (uint)_indexMask)
            : (int)(((ulong)mixedStripe * (uint)MaximumRetained) >> 32);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private ref T? GetSlot(int index)
    {
        return ref _items[FirstSlotOffset + index * CacheLineSlotStride].Element;
    }

    // GetStartIndex always yields an index below MaximumRetained, and the small store holds
    // FirstSlotOffset + MaximumRetained * CacheLineSlotStride elements, so the hot paths can
    // skip the bounds check. Only call this when _largeStore is null.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private ref T? GetHotSlot(int index)
    {
#if NET5_0_OR_GREATER
        // Add the constant first-slot offset separately from the scaled, zero-extended index so
        // the JIT folds it into the address displacement instead of computing it on every call.
        return ref Unsafe.Add(
            ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_items), FirstSlotOffset),
            (nint)(uint)index * CacheLineSlotStride).Element;
#else
        return ref GetSlot(index);
#endif
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void ClearIfDisposed()
    {
        if (Volatile.Read(ref _isDisposed) != 0)
        {
            Clear();
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void ThrowIfDisposed()
    {
        if (Volatile.Read(ref _isDisposed) != 0)
        {
            ThrowDisposed();
        }
    }

#if NET5_0_OR_GREATER
    [DoesNotReturn]
#endif
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static T ThrowDisposed()
    {
        throw new ObjectDisposedException(typeof(ObjectPool<T, TPolicy>).FullName);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void DisposeItem(T obj)
    {
        _policy.Destroy(obj);
    }

    private void DisposeRetained(T? obj, ref Exception? firstException)
    {
        if (obj is null)
        {
            return;
        }

        try
        {
            DisposeItem(obj);
        }
        catch (Exception exception)
        {
            firstException ??= exception;
        }
    }

    private struct ObjectWrapper
    {
        internal T? Element;
    }
}
