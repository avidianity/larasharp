using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Larasharp.Tests.Support.Tenancy;
using Xunit;

namespace Larasharp.Tests.Integration.Releases;

/// <summary>Runs one command of a release in its own operating system process, as a container does.</summary>
internal sealed class ReleaseProcess : IAsyncDisposable
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(40);

    private readonly Process process;
    private readonly ConcurrentQueue<string> output = new();
    private readonly ReleaseJournal journal;

    private ReleaseProcess(Process process, ReleaseJournal journal)
    {
        this.process = process;
        this.journal = journal;
        process.OutputDataReceived += (_, line) => output.Enqueue(line.Data ?? "");
        process.ErrorDataReceived += (_, line) => output.Enqueue(line.Data ?? "");
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
    }

    internal bool HasExited => process.HasExited;

    internal string Output => string.Join('\n', output);

    internal static ReleaseProcess Start(TenancyWorkspace app, string release, params string[] command) => Start(app, [ReleaseRunner.Argument, app.Root, release, .. command]);

    /// <summary>Starts a command of the control tool, with the action of <see cref="ControlRunner"/>.</summary>
    internal static ReleaseProcess StartControl(TenancyWorkspace app, params string[] command) => Start(app, [ControlRunner.Argument, app.Root, .. command]);

    private static ReleaseProcess Start(TenancyWorkspace app, string[] arguments)
    {
        var start = new ProcessStartInfo("dotnet", ["exec", typeof(ReleaseProcess).Assembly.Location, .. arguments])
        {
            WorkingDirectory = app.Root,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        return new ReleaseProcess(Process.Start(start)!, new ReleaseJournal(app.Root));
    }

    /// <summary>Waits until any release records the entry.</summary>
    internal Task WaitForAsync(string entry) => WaitUntilAsync(() => Task.FromResult(journal.Read().Contains(entry, StringComparer.Ordinal)));

    internal async Task WaitUntilAsync(Func<Task<bool>> condition)
    {
        var started = Stopwatch.GetTimestamp();
        while (!await condition().ConfigureAwait(false))
        {
            Assert.False(process.HasExited, $"The process ended early: {Output}");
            Assert.True(Stopwatch.GetElapsedTime(started) < Limit, $"Nothing happened in time. Journal: {string.Join(" | ", journal.Read())}. Output: {Output}");
            await Task.Delay(50, TenancyWorkspace.Token).ConfigureAwait(false);
        }
    }

    /// <summary>Sends the signal that a container runtime sends first when it stops a container.</summary>
    internal void Terminate()
    {
        Assert.False(process.HasExited, Output);
        Assert.Equal(0, SendSignal(process.Id, 15));
    }

    /// <summary>Ends the process at once, with SIGKILL on Unix, so none of its code runs any more.</summary>
    internal async Task KillAsync()
    {
        Assert.False(process.HasExited, Output);
        process.Kill();
        await process.WaitForExitAsync(TenancyWorkspace.Token).ConfigureAwait(false);
    }

    internal async Task ExitsAsync(int expected = 0)
    {
        await process.WaitForExitAsync(TenancyWorkspace.Token).WaitAsync(Limit, TenancyWorkspace.Token).ConfigureAwait(false);
        Assert.True(process.ExitCode == expected, $"Exit code {process.ExitCode}: {Output}");
    }

    public async ValueTask DisposeAsync()
    {
        if (!process.HasExited)
        {
            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
        }
        process.Dispose();
    }

    [DllImport("libc", EntryPoint = "kill")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int SendSignal(int process, int signal);
}
