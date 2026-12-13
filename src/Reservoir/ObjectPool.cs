#nullable enable

using System;
using System.Diagnostics;
#if NET10_0_OR_GREATER
using System.Runtime.CompilerServices;
#endif

namespace Reservoir;

/// <summary>
/// A thread-safe object pool for callers that prefer a policy instance or factory, with bounded
/// shared retention.
/// </summary>
/// <remarks>
/// This type stores policies through <see cref="IPooledObjectPolicy{T}"/>. Passing a struct policy
/// boxes it once and keeps policy calls type-erased. Performance-sensitive callers with a
/// compile-time-known struct policy should use <see cref="ObjectPool{T,TPolicy}"/> instead.
/// </remarks>
/// <typeparam name="T">The reference type stored by the pool.</typeparam>
[DebuggerNonUserCode]
public sealed class ObjectPool<T> : IDisposable
    where T : class
{
    private readonly ObjectPool<T, PolicyAdapter> _pool;

    /// <summary>Initializes a pool backed by a policy instance and default capacity.</summary>
    /// <remarks>
    /// A struct policy is boxed. Use <see cref="ObjectPool{T,TPolicy}"/> to specialize it.
    /// </remarks>
    public ObjectPool(IPooledObjectPolicy<T> policy)
        : this(policy, ObjectPool<T, PolicyAdapter>.DefaultMaximumRetained)
    {
    }

    /// <summary>Initializes a pool backed by a policy instance.</summary>
    /// <remarks>
    /// A struct policy is boxed. Use <see cref="ObjectPool{T,TPolicy}"/> to specialize it.
    /// </remarks>
    public ObjectPool(IPooledObjectPolicy<T> policy, int maxCapacity)
    {
#if NET6_0_OR_GREATER
        ArgumentNullException.ThrowIfNull(policy);
#else
        if (policy is null)
        {
            throw new ArgumentNullException(nameof(policy));
        }
#endif
        _pool = new ObjectPool<T, PolicyAdapter>(new PolicyAdapter(policy), maxCapacity);
    }

    /// <summary>Initializes a pool backed by a factory and default capacity.</summary>
    public ObjectPool(Func<T> factory)
        : this(factory, ObjectPool<T, PolicyAdapter>.DefaultMaximumRetained)
    {
    }

    /// <summary>Initializes a pool backed by a factory.</summary>
    public ObjectPool(Func<T> factory, int maxCapacity)
    {
#if NET6_0_OR_GREATER
        ArgumentNullException.ThrowIfNull(factory);
#else
        if (factory is null)
        {
            throw new ArgumentNullException(nameof(factory));
        }
#endif
#if NET10_0_OR_GREATER
        _pool = new ObjectPool<T, PolicyAdapter>(
            new PolicyAdapter(factory), maxCapacity, skipReset: true);
#else
        _pool = new ObjectPool<T, PolicyAdapter>(new PolicyAdapter(factory), maxCapacity);
#endif
    }

    /// <summary>Gets the default maximum number of objects retained by the shared tier.</summary>
    public static int DefaultMaximumRetained => ObjectPool<T, PolicyAdapter>.DefaultMaximumRetained;

    /// <summary>Gets the maximum number of objects retained by the bounded shared tier.</summary>
    public int MaximumRetained => _pool.MaximumRetained;

    /// <summary>Rents an object, creating one when no retained object is available.</summary>
    public T Rent()
    {
        return _pool.Rent();
    }

    /// <summary>Rents an object owned by a stack-only lease.</summary>
    public PooledLease<T> RentScoped()
    {
        return new(_pool, _pool.RentScopedValue());
    }

    /// <summary>Rents an object owned by a stack-only lease and also exposes the object directly.</summary>
    public PooledLease<T> RentScoped(out T value)
    {
        value = _pool.RentScopedValue();
        return new PooledLease<T>(_pool, value);
    }

    /// <summary>
    /// Transfers ownership of <paramref name="obj"/> back to the pool. Do not use or dispose it afterward.
    /// A factory pool retains objects without resetting them, even if they implement <see cref="IResettable"/>.
    /// The next renter may see the previous renter's data.
    /// </summary>
    /// <remarks>
    /// The pool discards objects returned when full or closed. A factory pool calls
    /// <see cref="IDisposable.Dispose"/> on each discarded object that implements <see cref="IDisposable"/>.
    /// A policy pool uses <see cref="IPooledObjectPolicy{T}.TryReset(T)"/> to prepare objects for reuse
    /// and calls <see cref="IPooledObjectPolicy{T}.Destroy(T)"/> on every discarded object.
    /// </remarks>
#if NET10_0_OR_GREATER
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
#endif
    public void Return(T obj)
    {
        _pool.Return(obj);
    }

    /// <summary>
    /// Removes all retained objects and leaves the pool usable.
    /// A factory pool calls <see cref="IDisposable.Dispose"/> on each removed object that implements
    /// <see cref="IDisposable"/>. A policy pool passes each removed object to
    /// <see cref="IPooledObjectPolicy{T}.Destroy(T)"/>.
    /// </summary>
    public void Clear()
    {
        _pool.Clear();
    }

    /// <summary>
    /// Permanently closes the pool and discards all retained objects and any objects returned afterward.
    /// A factory pool calls <see cref="IDisposable.Dispose"/> on each discarded object that implements
    /// <see cref="IDisposable"/>. A policy pool passes each discarded object to
    /// <see cref="IPooledObjectPolicy{T}.Destroy(T)"/>.
    /// </summary>
    public void Dispose()
    {
        _pool.Dispose();
    }

    internal readonly struct PolicyAdapter : IPooledObjectDestroyPolicy<T>
    {
        private readonly Func<T>? _factory;
        private readonly IPooledObjectPolicy<T>? _policy;

        internal PolicyAdapter(Func<T> factory)
        {
            _factory = factory;
            _policy = null;
        }

        internal PolicyAdapter(IPooledObjectPolicy<T> policy)
        {
            _factory = null;
            _policy = policy;
        }

        public T Create()
        {
            return _policy is null ? _factory!() : _policy.Create();
        }

        public bool TryReset(T obj)
        {
            return _policy?.TryReset(obj) ?? true;
        }

        public void Destroy(T obj)
        {
            if (_policy is not null)
            {
                _policy.Destroy(obj);
            }
            else if (obj is IDisposable disposable)
            {
                disposable.Dispose();
            }
        }
    }
}
