namespace Larasharp.Framework.Tenancy.Operations;

/// <summary>Runs the operations of one action. Derive from <see cref="OperationAction{TInput}"/>.</summary>
/// <param name="name">The name in <c>framework.operations.action</c>.</param>
internal abstract class OperationHandler(string name)
{
    internal string Name { get; } = name;

    /// <summary>Reads the input, and returns the work that runs or undoes the operation. It changes nothing yet.</summary>
    /// <exception cref="Exceptions.TenancyException">The input is not valid.</exception>
    internal abstract Func<OperationRun, CancellationToken, Task> Prepare(string input, bool isCancelled);
}
