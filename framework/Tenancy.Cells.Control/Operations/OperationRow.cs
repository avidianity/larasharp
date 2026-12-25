namespace Larasharp.Framework.Tenancy.Operations;

/// <summary>A row of <c>framework.operations</c>.</summary>
/// <param name="Id">The id of the operation.</param>
/// <param name="Action">The name of the action, such as <c>cell.create</c>.</param>
/// <param name="Input">The input of the action as JSON.</param>
/// <param name="Status">One of <c>pending</c>, <c>running</c>, <c>done</c> and <c>failed</c>.</param>
/// <param name="Step">The last step that started, only for people.</param>
/// <param name="Error">Why the operation failed.</param>
internal sealed record OperationRow(Guid Id, string Action, string Input, string Status, string? Step, string? Error)
{
    internal bool IsDone => Status == "done";

    internal bool IsFailed => Status == "failed";
}
