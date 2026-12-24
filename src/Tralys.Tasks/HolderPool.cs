namespace Tralys.Tasks;

/// <summary>Thread-local slot plus one per core, wait-free both ways; a return onto a taken slot drops the incumbent to the GC rather than contending.</summary>
internal static class HolderPool<T>
    where T : class, new()
{
    [ThreadStatic]
    private static T? t_local;

    private static readonly T?[] Slots = new T?[Environment.ProcessorCount];

    public static T Rent()
    {
        var item = t_local;
        if (item is not null)
        {
            t_local = null;
            return item;
        }

        int i = (int)((uint)Thread.GetCurrentProcessorId() % (uint)Slots.Length);
        item = Interlocked.Exchange(ref Slots[i], null);
        return item ?? new T();
    }

    public static void Return(T item)
    {
        var local = t_local;
        int i = (int)((uint)Thread.GetCurrentProcessorId() % (uint)Slots.Length);
        // Two slots with one item in them would have the next two rents share it.
        if (ReferenceEquals(local, item) || ReferenceEquals(Volatile.Read(ref Slots[i]), item))
        {
            AsyncFaults.Report(
                new InvalidOperationException("a pooled item was returned twice"),
                typeof(T).Name,
                default
            );
            return;
        }

        if (local is null)
            t_local = item;
        else
            Volatile.Write(ref Slots[i], item);
    }
}

/// <summary>Result placeholder so void and generic promise machinery share one implementation.</summary>
internal readonly struct Nothing;
