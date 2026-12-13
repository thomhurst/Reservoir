using System.Reflection;

namespace Reservoir.Benchmarks;

/// <summary>Pins a thread's home slot in a small <see cref="ObjectPool{T, TPolicy}"/>.</summary>
/// <remarks>
/// The pool caches each thread's stripe already mixed from its one-based ordinal, so writing a
/// raw ordinal would land threads on unintended slots. The comparison workflow compiles the
/// candidate's benchmarks against the baseline library, so the field and the mixing function are
/// found through reflection instead of being referenced directly: on the shared non-generic
/// <c>ThreadAffinity</c> holder first, then on the closed pool type that older library builds use.
/// </remarks>
internal sealed class SmallPoolAffinity
{
    private const BindingFlags StaticMembers = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static;

    private readonly FieldInfo _stripe;
    private readonly MethodInfo _mixStripe;

    /// <summary>Finds the thread-static stripe field and its mixing function for a closed pool type.</summary>
    internal SmallPoolAffinity(Type poolType)
    {
        Type? shared = poolType.Assembly.GetType("Reservoir.ThreadAffinity");
        _stripe = shared?.GetField("s_mixedStripe", StaticMembers)
            ?? poolType.GetField("s_threadStripe", StaticMembers)
            ?? throw new InvalidOperationException($"{poolType} has no thread stripe field.");
        _mixStripe = shared?.GetMethod("MixStripe", StaticMembers, null, [typeof(uint)], null)
            ?? poolType.GetMethod("MixStripe", StaticMembers, null, [typeof(uint)], null)
            ?? throw new InvalidOperationException($"{poolType} has no stripe mixing function.");
        if (_mixStripe.ReturnType != _stripe.FieldType)
        {
            throw new InvalidOperationException($"{poolType} mixes stripes to a type its stripe field does not hold.");
        }
    }

    /// <summary>Gets a worker's one-based ordinal: distinct per worker, or one shared ordinal when colliding.</summary>
    internal static uint GetOrdinal(int worker, bool colliding)
    {
        return colliding ? 1u : (uint)worker + 1u;
    }

    /// <summary>Sets the current thread's stripe to the one the pool derives from <paramref name="ordinal"/>.</summary>
    internal void Pin(uint ordinal)
    {
        if (ordinal == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(ordinal), "Ordinal zero marks an unassigned thread.");
        }

        _stripe.SetValue(null, _mixStripe.Invoke(null, [ordinal]));
    }
}
