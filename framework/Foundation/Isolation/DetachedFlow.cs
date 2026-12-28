namespace Larasharp.Framework.Foundation.Isolation;

/// <summary>Starts work that outlives its caller, without the caller's transaction, request, or isolation scope.</summary>
public static class DetachedFlow
{
    /// <summary>Runs work without inheriting the caller's execution context.</summary>
    public static Task Run(Func<Task> work)
    {
        if (ExecutionContext.IsFlowSuppressed())
            return Task.Run(work);
        using (ExecutionContext.SuppressFlow())
            return Task.Run(work);
    }

    /// <summary>Starts work like <see cref="Run"/>, but on its own thread until its first real wait. Use it for work that can block.</summary>
    public static Task RunOnOwnThread(Func<Task> work)
    {
        if (ExecutionContext.IsFlowSuppressed())
            return Start(work);
        using (ExecutionContext.SuppressFlow())
            return Start(work);

        static Task Start(Func<Task> work) =>
            Task.Factory.StartNew(work, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default).Unwrap();
    }
}
