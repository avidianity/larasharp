using Larasharp.Framework.Console.IO;
using Larasharp.Framework.Tenancy.Central;

namespace Larasharp.Framework.Tenancy.Operations;

/// <summary>One run of an operation, which has the lock of the control tool.</summary>
/// <param name="id">The id of the operation. It stays the same when the operation runs again.</param>
/// <param name="session">The connection that has the lock. All changes of the central database go through it.</param>
/// <param name="output">Shows progress and warnings to the operator.</param>
internal sealed class OperationRun(Guid id, CentralSession session, ConsoleOutput output)
{
    private readonly long usesBefore = session.Uses;

    internal Guid Id => id;

    internal CentralSession Session => session;

    internal ConsoleOutput Output => output;

    /// <summary>
    /// Gets a value indicating whether this run can have changed something. The first step sets it, and so does the first use of the session.
    /// It cannot tell reading from writing there, so check with <see cref="ControlDatabase.Sql"/> what must be right before the first change.
    /// </summary>
    internal bool HasChanged => session.Uses != usesBefore;

    /// <summary>
    /// Starts a step, and fails when this process lost the lock.
    /// Call it before each change outside of the central database.
    /// The system can suspend this process between this call and the change, and then the change comes after the loss of the lock.
    /// So the change must also be safe then, as the rules of <see cref="OperationAction{TInput}"/> say.
    /// </summary>
    internal async Task StepAsync(string step, CancellationToken cancellationToken)
    {
        await new OperationTable(session.Sql).SetStepAsync(id, step, cancellationToken).ConfigureAwait(false);
        output.Line($"  {step}");
    }
}
