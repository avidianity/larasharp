namespace Larasharp.Framework.Tenancy.Operations;

/// <summary>Runs the operations of one action. Derive from <see cref="OperationAction{TInput}"/>.</summary>
/// <param name="name">The name in <c>framework.operations.action</c>.</param>
internal abstract class OperationHandler(string name)
{
    internal string Name { get; } = name;

    internal abstract Task RunAsync(string input, OperationRun run, CancellationToken cancellationToken);

    internal abstract Task CancelAsync(string input, OperationRun run, CancellationToken cancellationToken);
}
