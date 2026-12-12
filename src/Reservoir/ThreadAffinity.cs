#nullable enable

using System;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Threading;

namespace Reservoir;

/// <summary>Per-thread stripe affinity shared by every pool and striped store.</summary>
/// <remarks>
/// The thread statics live on this non-generic class rather than on the generic pool types.
/// The runtime places a non-generic thread static in the module's flat thread-local block,
/// while a thread static on a generic type needs a per-instantiation lookup on every access,
/// and shared reference-type code (<c>__Canon</c>) adds a generic dictionary lookup on top.
/// One ordinal per thread also means a thread runs the interlocked assignment once per
/// process instead of once per closed pool or store type.
/// </remarks>
[DebuggerNonUserCode]
internal static class ThreadAffinity
{
    private const uint StripeHashMultiplier = 2_654_435_769u;

    // Cache only scalar affinity; retained objects remain enumerable in the shared stores.
    // The mixed form lets the small-pool hot paths skip the multiply between the thread-static
    // load and the slot's interlocked operation. Ordinals start at one and the multiplier is
    // odd, so a mixed value is never zero and zero marks an unassigned thread.
    [ThreadStatic]
    private static uint s_mixedStripe;

    // One-based ordinal for the striped stores; zero marks an unassigned thread.
    [ThreadStatic]
    private static int s_ordinal;

    // One-based index of the last successful remote stripe. Only cache affinity, never items or
    // store references; a store of any size can read this hint, so readers bound-check it.
    [ThreadStatic]
    private static int s_lastRentStripe;

    private static int s_nextOrdinal;

    /// <summary>Gets the current thread's mixed stripe, which is never zero.</summary>
    internal static uint MixedStripe
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get
        {
            uint mixedStripe = s_mixedStripe;
            if (mixedStripe == 0)
            {
                mixedStripe = AssignMixedStripe();
            }

            return mixedStripe;
        }
    }

    /// <summary>Gets the current thread's zero-based ordinal.</summary>
    internal static uint Ordinal
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get
        {
            int ordinal = s_ordinal;
            if (ordinal == 0)
            {
                ordinal = AssignOrdinal();
            }

            return unchecked((uint)(ordinal - 1));
        }
    }

    /// <summary>Gets or sets the one-based index of the thread's last remote stripe hit.</summary>
    internal static int LastRentStripe
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get
        {
            return s_lastRentStripe;
        }
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        set
        {
            s_lastRentStripe = value;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static uint MixStripe(uint ordinal)
    {
        return unchecked(ordinal * StripeHashMultiplier);
    }

    // Keep the interlocked assignment and thread-static writes off the inlined paths. Both
    // forms derive from one ordinal, so a thread takes a single ordinal per process.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static uint AssignMixedStripe()
    {
        int ordinal = s_ordinal;
        if (ordinal == 0)
        {
            ordinal = NextOrdinal();
            s_ordinal = ordinal;
        }

        uint mixedStripe = MixStripe(unchecked((uint)ordinal));
        s_mixedStripe = mixedStripe;
        return mixedStripe;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int AssignOrdinal()
    {
        int ordinal = NextOrdinal();
        s_ordinal = ordinal;
        return ordinal;
    }

    private static int NextOrdinal()
    {
        int ordinal;
        do
        {
            ordinal = Interlocked.Increment(ref s_nextOrdinal);
        }
        while (ordinal == 0);

        return ordinal;
    }
}
