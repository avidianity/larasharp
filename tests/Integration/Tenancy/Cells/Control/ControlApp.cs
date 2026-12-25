using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Tenancy;
using Larasharp.Framework.Tenancy.Central;

namespace Larasharp.Tests.Integration.Tenancy.Cells.Control;

/// <summary>The control tool on the central database of an application with cells.</summary>
/// <param name="cells">The application.</param>
/// <param name="parts">The parts of the tool, besides the one that runs operations.</param>
internal sealed class ControlApp(CellApp cells, params IServiceProviderModule[] parts)
{
    private readonly IReadOnlyList<IServiceProviderModule> parts = [new OperationsPart(), .. parts];

    internal CellApp Cells => cells;

    /// <summary>Runs one command like a process of its own, and returns its exit code with everything that it printed.</summary>
    internal async Task<(int Code, string Output)> RunAsync(CancellationToken cancellationToken, params string[] args)
    {
        using var output = new StringWriter();
        using var writer = TextWriter.Synchronized(output);
        var code = await CellControl.RunAsync(args, cells.Workspace.PathOf(""), parts, writer, writer, cancellationToken).ConfigureAwait(false);
        return (code, output.ToString());
    }

    internal Task<(int Code, string Output)> RunAsync(params string[] args) => RunAsync(CellApp.Token, args);

    /// <summary>Adds an operation, as a process that ended after this would leave it.</summary>
    internal Task AddAsync(Guid id, string action, string input, string status) => cells.ExecuteAsync(
        $"insert into framework.operations (id, action, input, status, requested_by) values ('{id}', '{action}', '{input}', '{status}', 'test')");

    /// <summary>Gives a test the services that a command would get.</summary>
    internal async Task UseAsync(Func<IServiceProvider, Task> test)
    {
        var services = new ControlCommands(cells.Workspace.PathOf(""), parts).CreateServices(ControlSettings.Read(cells.Workspace.PathOf("")));
        await using var lifetime = services.ConfigureAwait(false);
        await test(services).ConfigureAwait(false);
    }

    /// <summary>Gives a test the session that a running operation would have.</summary>
    internal Task LockAsync(Func<CentralSession, Task> test) => UseAsync(async services =>
    {
        var session = await services.GetRequiredService<ControlDatabase>().TryLockAsync(CellApp.Token).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Another process has the lock.");
        await using var lifetime = session.ConfigureAwait(false);
        await test(session).ConfigureAwait(false);
    });

    /// <summary>Ends the connection that has the lock, as the death of its process does.</summary>
    internal Task CutAsync() => cells.ExecuteAsync(
        "select pg_terminate_backend(pid) from pg_stat_activity where datname = current_database() and application_name = 'larasharp-control'");
}
