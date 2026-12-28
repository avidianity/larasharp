using Larasharp.App.Bootstrap;
using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Scheduling;
using Larasharp.Framework.Tenancy;

namespace Larasharp.Tests.Integration.Releases;

/// <summary>Is the entry point of the test application: it runs one console command like the application of a user.</summary>
internal static class ReleaseRunner
{
    internal const string Argument = "--release";

    /// <summary>Is long enough for the test to send a signal while the task runs.</summary>
    private static readonly TimeSpan SlowTask = TimeSpan.FromSeconds(2);

    internal static Task<int> RunAsync(string[] args)
    {
        var root = args[0];
        var release = new Release(root, args[1]);
        return ApplicationDefinition.Create(typeof(Application).Assembly).WithPackages(Packages.All)
            .WithProviders(() => HasCells(root) ? [new TenancyServiceProvider(), new CellsTenancyServiceProvider(), release] : [new TenancyServiceProvider(), release])
            .WithRouting(api: static web => web.MapControllers(), console: schedule => AddTasks(schedule, release))
            .WithMiddleware(static pipeline => pipeline.UseTenancy())
            .RunConsoleAsync(args[2..], root);
    }

    /// <summary>The test installs the package in the project folder, as a user does.</summary>
    private static bool HasCells(string root) =>
        Directory.GetFiles(Path.Combine(root, "database", "migrations"), "*_create_cell_tables.sql", SearchOption.AllDirectories).Length > 0;

    private static void AddTasks(Schedule schedule, Release release)
    {
        schedule.Call("slow", async _ =>
        {
            release.Record("start slow");
            await Task.Delay(SlowTask, CancellationToken.None).ConfigureAwait(false);
            release.Record("end slow");
        }).EveryMinute();
        schedule.Call("after", _ =>
        {
            release.Record("after");
            return Task.CompletedTask;
        }).EveryMinute();
    }
}
