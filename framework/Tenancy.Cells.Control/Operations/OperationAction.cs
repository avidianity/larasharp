using Larasharp.Framework.Tenancy.Exceptions;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Larasharp.Framework.Tenancy.Operations;

/// <summary>
/// An action that changes the deployment. Register it as an <see cref="OperationHandler"/>, and start it with <see cref="OperationConsole"/>.
/// Check first what can be wrong, and read the central database for that with <see cref="Central.CentralDatabase.Sql"/>. An error then blocks nobody.
/// The first change comes with the first <see cref="OperationRun.StepAsync"/> or the first use of <see cref="OperationRun.Session"/>.
/// After it, every error keeps all other operations back, until the operator continues this one or gives it up.
/// Only a <see cref="NothingLeftClosedException"/> ends that, so throw it on purpose, and only when nothing is left closed or half done.
/// A process can die at any point, and the next one then runs the action again from its beginning.
/// So each step looks at the real state first, and changes only what is missing.
/// The token ends when the operator stops the process, and when the process loses the lock. Give it to everything that can wait.
/// A suspended process can still make one change after it lost the lock, when another process already works. Two tools can
/// also overlap for up to about 2 seconds after the connection was closed, because the first one does not notice that at once. So a change outside
/// of the central database uses names that only this operation has, such as the ID of the operation in the name of a new database.
/// It checks the state in the same statement when that is possible, and it never deletes or replaces something by a name that others use.
/// The input is stored in the central database, so it must never contain a secret.
/// After a finished operation the same command starts a new one. When a second run would do harm, the input names the row that the
/// operator meant, such as the ID of the move to undo, and the action refuses when this row does not have the expected state any more.
/// </summary>
/// <typeparam name="TInput">The input. It names everything that the action must know, because another process can run it.</typeparam>
internal abstract class OperationAction<TInput> : OperationHandler
    where TInput : class
{
    private readonly JsonTypeInfo<TInput> type;

    /// <param name="name">The name in <c>framework.operations.action</c>, which has a fixed list.</param>
    /// <param name="type">How to read and write the input. It must refuse unknown fields.</param>
    protected OperationAction(string name, JsonTypeInfo<TInput> type)
        : base(name)
    {
        if (type.Options.UnmappedMemberHandling != JsonUnmappedMemberHandling.Disallow)
            throw new ArgumentException("The input must refuse unknown fields. Set UnmappedMemberHandling to Disallow.", nameof(type));
        this.type = type;
    }

    internal string Write(TInput input) => JsonSerializer.Serialize(input, type);

    internal sealed override Func<OperationRun, CancellationToken, Task> Prepare(string input, bool isCancelled)
    {
        var known = Read(input);
        return isCancelled
            ? (run, cancellationToken) => CancelAsync(known, run, cancellationToken)
            : (run, cancellationToken) => RunAsync(known, run, cancellationToken);
    }

    /// <summary>
    /// Runs all steps. A <see cref="TenancyException"/> tells the operator why it failed and what to do.
    /// Throw a <see cref="NothingLeftClosedException"/> instead when it is safe that other operations run after it.
    /// </summary>
    protected abstract Task RunAsync(TInput input, OperationRun run, CancellationToken cancellationToken);

    /// <summary>
    /// Undoes what an earlier run left, so nothing stays closed or half done. It runs only for an operation that started.
    /// A process can die here too, and an earlier run can have stopped at any point, also after its last step.
    /// Other operations can have finished since. Undo only what still belongs to this operation, and check that in the same statement.
    /// Throw a <see cref="TenancyException"/> when there is no way back. The operator can then go on with <c>operation:retry</c>.
    /// The rules for exceptions are the same as for a run.
    /// </summary>
    protected abstract Task CancelAsync(TInput input, OperationRun run, CancellationToken cancellationToken);

    private TInput Read(string input)
    {
        try
        {
            return JsonSerializer.Deserialize(input, type) ?? throw new JsonException("It is empty.");
        }
        catch (JsonException error)
        {
            throw new TenancyException($"The input of {Name} is not valid: {error.Message}", error);
        }
    }
}
