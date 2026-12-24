namespace Larasharp.Framework.Foundation;

/// <summary>Starts work that outlives its caller, without the caller's transaction, request, or isolation scope.</summary>
internal static class DetachedFlow
{
    internal static Task Run(Func<Task> work)
    {
        if (ExecutionContext.IsFlowSuppressed())
            return Task.Run(work);
        using (ExecutionContext.SuppressFlow())
            return Task.Run(work);
    }
}
