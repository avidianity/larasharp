using System.Text.Json.Nodes;

namespace Larasharp.Framework.Tenancy.Operations;

/// <summary>A row of <c>framework.operations</c>.</summary>
/// <param name="Id">The id of the operation.</param>
/// <param name="Action">The name of the action, such as <c>cell.create</c>.</param>
/// <param name="Input">The input of the action as JSON.</param>
/// <param name="Status">One of the constants of this type, or <c>pending</c>.</param>
/// <param name="Step">The last step that started, only for people.</param>
/// <param name="Error">Why the operation failed.</param>
/// <param name="HasStarted">Whether the action ran since the operation was added or undone, also when somebody retried it later.</param>
/// <param name="IsCancelled">Whether the operator gave the operation up. The next run undoes it.</param>
internal sealed record OperationRow(
    Guid Id, string Action, string Input, string Status, string? Step, string? Error, bool HasStarted, bool IsCancelled)
{
    private const int Shown = 400;

    /// <summary>A process runs the action, or died while it did.</summary>
    internal const string Running = "running";

    internal const string Done = "done";

    /// <summary>It ended before its first change, or the action promised that nothing is left closed. Other operations can run.</summary>
    internal const string Failed = "failed";

    /// <summary>The operator gave it up, and it is undone. A later cancellation changes nothing.</summary>
    internal const string Undone = "cancelled";

    /// <summary>It ended with an error after its first change, and can have left a tenant closed. No other operation runs before a retry or a cancellation.</summary>
    internal const string Broken = "broken";

    internal bool IsDone => Status == Done;

    internal bool IsUndone => Status == Undone;

    internal bool IsBroken => Status == Broken;

    internal bool IsRunning => Status == Running;

    /// <summary>Gets a value indicating whether no process works on it, and none will before the operator asks for it.</summary>
    internal bool HasEnded => Status is Done or Failed or Undone or Broken;

    /// <summary>Gets the command that goes on in the same direction. A retry would turn a cancellation around.</summary>
    internal string NextCommand => $"'{(IsCancelled ? "operation:cancel" : "operation:retry")} {Id}'";

    /// <summary>Gets a value indicating whether the action passed its point of no return. Its error then names the retry as the only way.</summary>
    internal bool OnlyGoesForward => Error?.Contains(RetryCommand, StringComparison.Ordinal) == true;

    private string RetryCommand => $"'operation:retry {Id}'";

    /// <summary>Gets the input without the fields that are long and tell the operator nothing.</summary>
    private string ShortInput
    {
        get
        {
            var fields = JsonNode.Parse(Input)!.AsObject();
            fields.Remove("description");
            fields.Remove("source_keys");
            var text = string.Join(", ", fields.Select(static item => $"{item.Key}: {item.Value?.ToJsonString() ?? "null"}"));
            return text.Length <= Shown ? text : $"{text[..Shown]}...";
        }
    }

    /// <summary>Gets why no other operation may run while this one is interrupted or broken, and what the operator can do.</summary>
    internal string BlockReason => this switch
    {
        { IsBroken: true } => $"{(IsCancelled ? "The cancellation of operation" : "Operation")} {Id} ({Action} {ShortInput}) failed, and can have left something half done. {Choices}",
        { IsCancelled: true } => $"The cancellation of operation {Id} ({Action} {ShortInput}) was interrupted. Continue it with {NextCommand}.",
        _ => $"Operation {Id} ({Action} {ShortInput}) was interrupted. {Choices}",
    };

    /// <summary>Gets the ways to go on that exist, and first the one that keeps the direction.</summary>
    internal string Choices => this switch
    {
        { OnlyGoesForward: true } => $"Continue it with {RetryCommand}.",
        { IsCancelled: true } => $"Continue the cancellation with {NextCommand}. The command {RetryCommand} instead runs it forward to its end.",
        _ => $"Continue it with {NextCommand}, or give it up with 'operation:cancel {Id}'.",
    };
}
