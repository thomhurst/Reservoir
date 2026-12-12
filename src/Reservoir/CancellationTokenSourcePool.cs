#nullable enable

using System;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Threading;

namespace Reservoir;

/// <summary>
/// Provides pools of reusable <see cref="CancellationTokenSource"/> instances.
/// </summary>
/// <remarks>
/// For <see cref="Rent"/> and <see cref="RentLinked(CancellationToken)"/>, dispose the source
/// exactly once as its sole owner. For either <c>RentScoped</c> overload, dispose only the lease.
/// Disposing the borrowed source directly can return it to the pool while the lease still owns it.
/// Except for the upstream callback owned by <see cref="RentLinked(CancellationToken)"/>,
/// no token readers or cancellation operations may remain in flight at disposal because
/// <c>CancellationTokenSource.TryReset()</c> is not thread-safe with concurrent use. Linked rentals
/// register an upstream token with a pooled source; they do not pool sources created by
/// <see cref="CancellationTokenSource.CreateLinkedTokenSource(CancellationToken[])"/>.
/// </remarks>
[DebuggerNonUserCode]
public sealed class CancellationTokenSourcePool : IDisposable
{
    private readonly ObjectPool<PooledCancellationTokenSource, Policy> _pool;
    private int _isDisposed;

    /// <summary>Gets the shared pool.</summary>
    public static CancellationTokenSourcePool Shared
    {
        get;
    } = new();

    /// <summary>Initializes a pool with the default capacity.</summary>
    public CancellationTokenSourcePool()
        : this(ObjectPool<PooledCancellationTokenSource, Policy>.DefaultMaximumRetained)
    {
    }

    /// <summary>Initializes a pool with a custom capacity.</summary>
    public CancellationTokenSourcePool(int maxCapacity)
    {
        _pool = new ObjectPool<PooledCancellationTokenSource, Policy>(new Policy(this), maxCapacity);
    }

    /// <summary>Gets the maximum number of sources retained by this pool.</summary>
    public int MaximumRetained => _pool.MaximumRetained;

    /// <summary>Rents a source that returns to this pool when disposed.</summary>
    public CancellationTokenSource Rent()
    {
        return _pool.Rent();
    }

    /// <summary>
    /// Rents a source canceled by <paramref name="upstreamToken"/> that returns to this pool when
    /// disposed.
    /// </summary>
    /// <remarks>
    /// Disposal unregisters the upstream token and waits for any in-flight upstream callback before
    /// the source can be reused. A token that cannot be canceled uses the normal <see cref="Rent"/>
    /// path.
    /// </remarks>
    public CancellationTokenSource RentLinked(CancellationToken upstreamToken)
    {
        PooledCancellationTokenSource source = _pool.Rent();

        if (upstreamToken.CanBeCanceled)
        {
            source.RegisterUpstream(upstreamToken);
        }

        return source;
    }

    /// <summary>
    /// Rents a source owned by a stack-only lease. Dispose only the lease.
    /// Never dispose the borrowed source directly or use it after the lease is disposed.
    /// </summary>
    public Lease RentScoped()
    {
        return new(this, RentScopedValue());
    }

    /// <summary>
    /// Rents a source owned by a stack-only lease. Dispose only the lease.
    /// Never dispose <paramref name="source"/> directly or use it after the lease is disposed.
    /// </summary>
    public Lease RentScoped(out CancellationTokenSource source)
    {
        PooledCancellationTokenSource pooledSource = RentScopedValue();
        source = pooledSource;
        return new Lease(this, pooledSource);
    }

    /// <summary>
    /// Disposes all retained sources while leaving the pool usable.
    /// </summary>
    public void Clear()
    {
        _pool.Clear();
    }

    /// <summary>
    /// Disposes all retained sources and permanently closes the pool.
    /// </summary>
    /// <remarks>Disposing <see cref="Shared"/> clears it without closing it.</remarks>
    public void Dispose()
    {
        if (ReferenceEquals(this, Shared))
        {
            Clear();
            return;
        }

        if (Interlocked.Exchange(ref _isDisposed, 1) == 0)
        {
            _pool.Dispose();
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private PooledCancellationTokenSource RentScopedValue()
    {
        ThrowIfDisposed();
        PooledCancellationTokenSource source = _pool.RentWithoutLifecycle();
        if (Volatile.Read(ref _isDisposed) == 0)
        {
            return source;
        }

        _pool.Destroy(source);
        return ThrowDisposed();
    }

    private void ReturnScoped(PooledCancellationTokenSource source)
    {
        if (Volatile.Read(ref _isDisposed) != 0)
        {
            _pool.Destroy(source);
            return;
        }

        if (TryReset(source))
        {
            _pool.ReturnWithoutResetWithLifecycle(source);
        }
    }

    private bool TryReset(PooledCancellationTokenSource source)
    {
        try
        {
            if (new Policy(this).TryReset(source))
            {
                return true;
            }
        }
        catch
        {
            _pool.Destroy(source);
            throw;
        }

        _pool.Destroy(source);
        return false;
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
    private static PooledCancellationTokenSource ThrowDisposed()
    {
        throw new ObjectDisposedException(typeof(CancellationTokenSourcePool).FullName);
    }

    private void Return(PooledCancellationTokenSource source)
    {
        _pool.Return(source);
    }

    [DebuggerNonUserCode]
    internal sealed class PooledCancellationTokenSource : CancellationTokenSource
    {
        private readonly CancellationTokenSourcePool _owner;
        private CancellationTokenRegistration _upstreamRegistration;

        internal PooledCancellationTokenSource(CancellationTokenSourcePool owner)
        {
            _owner = owner;
        }

        internal void RegisterUpstream(CancellationToken upstreamToken)
        {
#if NETCOREAPP3_0_OR_GREATER
            _upstreamRegistration = upstreamToken.UnsafeRegister(
                static state => ((CancellationTokenSource)state!).Cancel(),
                this);
#else
            _upstreamRegistration = upstreamToken.Register(
                static state => ((CancellationTokenSource)state!).Cancel(),
                this,
                useSynchronizationContext: false);
#endif
        }

        // Cold: reached only when a full or disposed pool rejects a source.
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal void DisposePermanently()
        {
            DisposeUpstreamRegistration();
            base.Dispose(true);
        }

        /// <inheritdoc />
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                DisposeUpstreamRegistration();
                _owner.Return(this);
            }
        }

        private void DisposeUpstreamRegistration()
        {
            CancellationTokenRegistration registration = _upstreamRegistration;
            _upstreamRegistration = default;
            registration.Dispose();
        }
    }

    /// <summary>Owns a rented source and returns it on disposal.</summary>
    [DebuggerNonUserCode]
    public ref struct Lease
    {
        private readonly CancellationTokenSourcePool? _pool;
#pragma warning disable IDE0044 // Keep TryRelease calls on the lease field free of defensive copies.
        private ScopedPoolLease<PooledCancellationTokenSource> _lease;
#pragma warning restore IDE0044

        internal Lease(CancellationTokenSourcePool pool, PooledCancellationTokenSource source)
        {
            _pool = pool;
            _lease = new ScopedPoolLease<PooledCancellationTokenSource>(source);
        }

        /// <summary>
        /// Gets the source borrowed from this lease. Dispose only the lease.
        /// Never dispose the source directly or use it after the lease is disposed.
        /// </summary>
        public readonly CancellationTokenSource Value
            => _lease.Value;

        /// <summary>Returns the source. Repeated calls and stale copies are ignored.</summary>
        public void Dispose()
        {
            if (_lease.TryRelease(out PooledCancellationTokenSource source))
            {
                _pool!.ReturnScoped(source);
            }
        }
    }

    internal readonly struct Policy : IPooledObjectDestroyPolicy<PooledCancellationTokenSource>
    {
#if !NET6_0_OR_GREATER
        private static readonly Func<CancellationTokenSource, bool>? s_tryReset = RuntimeCompatibility.CreateParameterlessBooleanMethod<CancellationTokenSource>(
                "TryReset");
#endif

        private readonly CancellationTokenSourcePool _owner;

        internal Policy(CancellationTokenSourcePool owner)
        {
            _owner = owner;
        }

        public PooledCancellationTokenSource Create()
        {
            return new(_owner);
        }

        public bool TryReset(PooledCancellationTokenSource source)
        {
#if NET6_0_OR_GREATER
            // TryReset disarms the runtime timer and rejects reuse once its callback was queued.
            // ObjectPool permanently disposes the source whenever this returns false.
            return source.TryReset();
#else
            return s_tryReset?.Invoke(source) == true;
#endif
        }

        public void Destroy(PooledCancellationTokenSource source)
        {
            source.DisposePermanently();
        }
    }
}
