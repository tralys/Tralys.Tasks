namespace Tralys.Tasks;

/// <summary>The labels this assembly creates itself, so every process that loads it carries them in its label budget.</summary>
public static class TaskLabels
{
    /// <summary>A post through a loop's synchronization context, as when a plain <see cref="Task"/> comes back to it.</summary>
    public static readonly AwaitLabel ContextPost = AwaitLabel.Create("Context.Post");
}
