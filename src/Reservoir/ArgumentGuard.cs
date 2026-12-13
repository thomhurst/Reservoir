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
    internal static void ThrowIfReturnedNull(object? obj, string paramName)
    {
#if NET6_0_OR_GREATER
        ArgumentNullException.ThrowIfNull(obj, paramName);
#else
        if (obj is null)
        {
            ThrowReturnedNull(paramName);
        }
#endif
    }

#if !NET6_0_OR_GREATER
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowReturnedNull(string paramName)
    {
        throw new ArgumentNullException(paramName);
    }
#endif
}
