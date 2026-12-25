using Larasharp.Framework.Console.IO;
using Larasharp.Framework.Tenancy.Central;

namespace Larasharp.Framework.Tenancy.Operations;

/// <summary>One run of an operation, which has the lock of the control tool.</summary>
/// <param name="id">The id of the operation. It stays the same when the operation runs again.</param>
/// <param name="session">The connection that has the lock. All changes of the central database go through it.</param>
/// <param name="output">Shows progress and warnings to the operator.</param>
internal sealed class OperationRun(Guid id, CentralSession session, ConsoleOutput output)
{
    internal Guid Id => id;

    internal CentralSession Session => session;

    internal ConsoleOutput Output => output;

    /// <summary>
    /// Starts a step, and fails when this process lost the lock.
    /// Call it before each change outside of the central database, because only this stops a process that lost the lock.
    /// A change that already runs cannot be stopped, so the next process can meet it.
    /// </summary>
    internal async Task StepAsync(string step, CancellationToken cancellationToken)
    {
        await new OperationTable(session.Sql).SetStepAsync(id, step, cancellationToken).ConfigureAwait(false);
        output.Line($"  {step}");
    }
}
