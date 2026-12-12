#nullable enable

namespace Reservoir;

/// <summary>
/// Caches per-policy type tests that the return path reads on every call.
/// </summary>
/// <typeparam name="TPolicy">The pool policy type.</typeparam>
internal static class ResetPolicyTraits<TPolicy>
{
    // A static readonly field instead of `default(TPolicy) is INonThrowingResetPolicy`: the
    // .NET 8 and .NET 10 crossgen2 do not fold that test for value-type instantiations, so
    // ReadyToRun code boxes the policy on every return until tier-up (dotnet/runtime#135892).
    // Tier-1 code reads an initialized static readonly bool as a constant and drops the dead branch.
    internal static readonly bool IsNonThrowing = typeof(INonThrowingResetPolicy).IsAssignableFrom(typeof(TPolicy));
}
