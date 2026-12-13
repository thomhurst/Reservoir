using System.Runtime.CompilerServices;

namespace Reservoir.Benchmarks;

// A/B only. The compiler prefers the applicable instance method on each library.
internal static class StoreCompatibility
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static T? TryPop<T>(this StripedObjectStore<T> store)
        where T : class
    {
        return store.TryPop(out T? item) ? item : null;
    }

    // The candidate binds directly to its parameterless instance method. This overload
    // only allows the unused baseline extension above to compile against that library.
    private static bool TryPop<T>(this StripedObjectStore<T> store, out T? item)
        where T : class
    {
        throw new InvalidOperationException("Unexpected TryPop overload resolution.");
    }
}
