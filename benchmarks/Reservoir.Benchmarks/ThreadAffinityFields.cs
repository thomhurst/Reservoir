using System.Reflection;

namespace Reservoir.Benchmarks;

/// <summary>Finds the thread-static affinity fields that benchmarks pin per worker.</summary>
/// <remarks>
/// The comparison workflow runs this benchmark project against both the baseline and the
/// candidate library, so look up the shared non-generic holder first and fall back to the
/// per-type fields that older library builds declare.
/// </remarks>
internal static class ThreadAffinityFields
{
    private const BindingFlags StaticFields = BindingFlags.NonPublic | BindingFlags.Static;

    /// <summary>Gets the field that holds a striped store's one-based thread ordinal.</summary>
    internal static FieldInfo StoreOrdinal(Type storeType)
    {
        return Find("s_ordinal", storeType);
    }

    private static FieldInfo Find(string sharedName, Type legacyOwner)
    {
        Type? shared = typeof(ObjectPool<>).Assembly.GetType("Reservoir.ThreadAffinity");
        return shared?.GetField(sharedName, StaticFields)
            ?? legacyOwner.GetField("s_threadStripe", StaticFields)
            ?? throw new InvalidOperationException($"No thread affinity field found for {legacyOwner}.");
    }
}
