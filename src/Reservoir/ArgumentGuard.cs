#nullable enable

using System;
using System.Diagnostics;
#if !NET6_0_OR_GREATER
using System.Runtime.CompilerServices;
#endif

namespace Reservoir;

/// <summary>Argument checks that keep exception construction out of hot callers.</summary>
[DebuggerNonUserCode]
internal static class ArgumentGuard
{
    /// <summary>Throws <see cref="ArgumentNullException"/> for a <see langword="null"/> returned object.</summary>
    /// <remarks>The parameter is named <c>obj</c> to match <see cref="ObjectPool{T}.Return(T)"/>.</remarks>
    internal static void ThrowIfReturnedNull(object? obj)
    {
#if NET6_0_OR_GREATER
        ArgumentNullException.ThrowIfNull(obj, "obj");
#else
        if (obj is null)
        {
            ThrowReturnedNull();
        }
#endif
    }

#if !NET6_0_OR_GREATER
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowReturnedNull()
    {
        throw new ArgumentNullException("obj");
    }
#endif
}
