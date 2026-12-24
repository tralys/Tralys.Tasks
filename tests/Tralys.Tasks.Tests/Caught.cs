namespace Tralys.Tasks.Tests;

internal static class Caught
{
    /// <summary>The exception the await produced, or null; caught at the await, since an async Task wrapper would rewrap the cancellation.</summary>
    public static async Task<Exception?> Of(ValueTask task)
    {
        try
        {
            await task;
            return null;
        }
        catch (Exception e)
        {
            return e;
        }
    }

    /// <inheritdoc cref="Of(ValueTask)"/>
    public static async Task<Exception?> Of<T>(ValueTask<T> task)
    {
        try
        {
            _ = await task;
            return null;
        }
        catch (Exception e)
        {
            return e;
        }
    }

    /// <inheritdoc cref="Of(ValueTask)"/>
    public static async Task<Exception?> Of(GuardedAwaitable awaitable)
    {
        try
        {
            await awaitable;
            return null;
        }
        catch (Exception e)
        {
            return e;
        }
    }

    /// <inheritdoc cref="Of(ValueTask)"/>
    public static async Task<Exception?> Of<T>(GuardedAwaitable<T> awaitable)
    {
        try
        {
            _ = await awaitable;
            return null;
        }
        catch (Exception e)
        {
            return e;
        }
    }
}
