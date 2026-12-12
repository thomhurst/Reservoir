using System.Reflection;

namespace Reservoir.Benchmarks;

// Bench-branch shim only: lets the store benchmarks compile against both the baseline
// (bool TryPop(out T?)) and the candidate (T? TryPop()) library in one A/B run.
internal static class StripedObjectStorePop<T>
    where T : class
{
    private delegate bool OutPop(StripedObjectStore<T> store, out T? item);

    private static readonly Func<StripedObjectStore<T>, T?>? s_pop = Bind<Func<StripedObjectStore<T>, T?>>(Type.EmptyTypes);
    private static readonly OutPop? s_outPop = Bind<OutPop>([typeof(T).MakeByRefType()]);

    internal static T? Pop(StripedObjectStore<T> store)
    {
        if (s_pop is not null)
        {
            return s_pop(store);
        }

        return s_outPop!(store, out T? item) ? item : null;
    }

    private static TDelegate? Bind<TDelegate>(Type[] parameters)
        where TDelegate : Delegate
    {
        MethodInfo? method = typeof(StripedObjectStore<T>).GetMethod(
            "TryPop",
            BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public,
            null,
            parameters,
            null);
        return method is null ? null : (TDelegate)Delegate.CreateDelegate(typeof(TDelegate), method);
    }
}
