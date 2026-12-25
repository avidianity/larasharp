namespace Larasharp.Framework.Tenancy.Operations;

/// <summary>A row of <c>framework.operations</c>.</summary>
/// <param name="Id">The id of the operation.</param>
/// <param name="Action">The name of the action, such as <c>cell.create</c>.</param>
/// <param name="Input">The input of the action as JSON.</param>
/// <param name="Status">One of <c>pending</c>, <c>running</c>, <c>done</c> and <c>failed</c>.</param>
/// <param name="Step">The last step that started, only for people.</param>
/// <param name="Error">Why the operation failed.</param>
/// <param name="HasStarted">Whether the action ran before, also when somebody retried the operation later.</param>
/// <param name="IsCancelled">Whether the operator gave the operation up. The next run undoes it.</param>
internal sealed record OperationRow(
    Guid Id, string Action, string Input, string Status, string? Step, string? Error, bool HasStarted, bool IsCancelled)
{
    /// <summary>The error of an operation that was given up, and left nothing behind.</summary>
    internal const string Cancelled = "It was cancelled.";

    internal bool IsDone => Status == "done";

    internal bool IsFailed => Status == "failed";

    /// <summary>Gets a value indicating whether a process runs the action, or died while it did.</summary>
    internal bool IsRunning => Status == "running";
}
