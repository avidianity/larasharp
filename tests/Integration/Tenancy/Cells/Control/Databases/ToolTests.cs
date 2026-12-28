using Larasharp.Framework.Tenancy.Exceptions;
using Npgsql;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.Versioning;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy.Cells.Control.Databases;

[Collection(CopyGroup.Name)]
[UnsupportedOSPlatform("windows")]
public sealed class ToolTests(CopyServers servers)
{
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(20);

    /// <summary>Nothing cleans up after a killed tool, and its session still ends. The other tests rely on this, also where the tool runs in a container.</summary>
    [DatabaseFact]
    public async Task AKilledToolLeavesNoSession()
    {
        var move = await servers.CreateAsync(between: true, isSmall: true).ConfigureAwait(false);
        var blocker = await LockAsync(move).ConfigureAwait(false);
        await using (blocker.ConfigureAwait(false))
        {
            var start = new ProcessStartInfo(Path.Combine(servers.Tools, "pg_dump")) { RedirectStandardOutput = true };
            foreach (var (name, value) in ((string, string)[])[
                ("PGHOST", blocker.Host!), ("PGPORT", $"{blocker.Port}"), ("PGUSER", move.From.Control), ("PGPASSWORD", CopyServer.Password),
                ("PGDATABASE", move.Source), ("PGAPPNAME", $"killed-{move.Move.Id:N}"), ("PGOPTIONS", "-c client_connection_check_interval=500"),
            ])
            {
                start.Environment[name] = value;
            }

            using var tool = Process.Start(start)!;
            var sessions = $"select 1 from pg_stat_activity where application_name = 'killed-{move.Move.Id:N}' and wait_event_type = 'Lock'";
            await WaitAsync(async () => (await move.From.RunAsync("postgres", sessions).ConfigureAwait(false)).Length > 0).ConfigureAwait(false);
            tool.Kill(entireProcessTree: false);
            await WaitAsync(async () => (await move.From.RunAsync("postgres", sessions).ConfigureAwait(false)).Length == 0).ConfigureAwait(false);
        }
    }

    /// <summary>A lock holds the real dump. The caller cancels, and the dump ends on the computer and on the server.</summary>
    [DatabaseFact]
    public async Task ACancelledDumpEndsAndLeavesNoFile()
    {
        var move = await FenceAsync().ConfigureAwait(false);
        var blocker = await LockAsync(move).ConfigureAwait(false);
        await using (blocker.ConfigureAwait(false))
        {
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(MoveCase.Token);
            var copy = move.Copy.CopyAsync(move.Move, stop.Token);
            await WaitAsync(async () => (await move.From.RunAsync(
                "postgres", $"select 1 from pg_stat_activity where datname = '{move.Source}' and wait_event_type = 'Lock'").ConfigureAwait(false)).Length > 0).ConfigureAwait(false);
            Assert.Equal(
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute,
                File.GetUnixFileMode(Path.Combine(servers.Dumps, $"larasharp-move-{move.Move.Id:N}")));

            await StopAsync(stop, copy).ConfigureAwait(false);
            await move.AssertNothingLeftAsync().ConfigureAwait(false);
            Assert.Empty(Directory.GetFileSystemEntries(servers.Dumps));
        }

        await move.Copy.CopyAsync(move.Move, MoveCase.Token).ConfigureAwait(false);
        await move.Copy.CheckAsync(move.Move, MoveCase.Token).ConfigureAwait(false);
    }

    /// <summary>A cancelled tool also ends its own child processes.</summary>
    [DatabaseTheory]
    [InlineData("pg_dump")]
    [InlineData("pg_restore")]
    public async Task ACancelledToolEndsWithItsChildren(string tool)
    {
        var move = await FenceAsync().ConfigureAwait(false);
        var tools = await WriteToolAsync(tool, "sleep 600 &\necho $! > \"$here/child\"\nmv \"$here/child\" \"$here/ready\"\nwait").ConfigureAwait(false);
        var ready = Path.Combine(tools, "ready");
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(MoveCase.Token);
        var copy = servers.CreateCopy(tools).CopyAsync(move.Move, stop.Token);
        await WaitAsync(() => Task.FromResult(File.Exists(ready))).ConfigureAwait(false);
        var child = int.Parse(await File.ReadAllTextAsync(ready, MoveCase.Token).ConfigureAwait(false), CultureInfo.InvariantCulture);
        Assert.True(IsRunning(child));

        await StopAsync(stop, copy).ConfigureAwait(false);
        await WaitAsync(() => Task.FromResult(!IsRunning(child))).ConfigureAwait(false);
        Assert.Empty(Directory.GetFileSystemEntries(servers.Dumps));
        await move.Copy.DropCopyAsync(move.Move, MoveCase.Token).ConfigureAwait(false);
        await move.Copy.OpenAsync(move.Move, MoveCase.Token).ConfigureAwait(false);
        await move.AssertSourceWorksAsync().ConfigureAwait(false);
    }

    [DatabaseTheory]
    [InlineData("pg_dump")]
    [InlineData("pg_restore")]
    public async Task AFailedToolTellsNoSecretAndLeavesNoFile(string tool)
    {
        var move = await FenceAsync().ConfigureAwait(false);
        var tools = await WriteToolAsync(tool, $"""
            echo "$@" > "$here/arguments"
            echo "{tool}: error: COPY failed for table \"notes\": ERROR: wrong value: \"a rowCanaryValue row\"" >&2
            echo "{tool}: error: the server said $PGPASSWORD" >&2
            echo "CONTEXT: another rowCanaryValue row" >&2
            exit 3
            """).ConfigureAwait(false);

        var refusal = await Assert.ThrowsAsync<TenancyException>(() => servers.CreateCopy(tools).CopyAsync(move.Move, MoveCase.Token)).ConfigureAwait(false);

        Assert.Contains("exit code 3", refusal.Message, StringComparison.Ordinal);
        Assert.Contains("COPY failed for table \"notes\"", refusal.Message, StringComparison.Ordinal);
        Assert.Contains("the server said ***", refusal.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("rowCanaryValue", refusal.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(CopyServer.Password, refusal.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(CopyServer.Password, await File.ReadAllTextAsync(Path.Combine(tools, "arguments"), MoveCase.Token).ConfigureAwait(false), StringComparison.Ordinal);
        Assert.Empty(Directory.GetFileSystemEntries(servers.Dumps));
        await move.Copy.CopyAsync(move.Move, MoveCase.Token).ConfigureAwait(false);
        await move.Copy.CheckAsync(move.Move, MoveCase.Token).ConfigureAwait(false);
    }

    [DatabaseFact]
    public async Task AMissingOrWrongToolIsFoundFirst()
    {
        var move = await servers.CreateAsync(between: true, isSmall: true).ConfigureAwait(false);
        var old = await WriteToolAsync("pg_dump", "echo 'pg_dump (PostgreSQL) 18.6'").ConfigureAwait(false);
        var silent = await WriteToolAsync("pg_restore", "exit 1").ConfigureAwait(false);
        foreach (var (tools, dumps, reason) in ((string, string?, string)[])[
            (old, null, "pg_dump has version 18"),
            (silent, null, "pg_restore does not tell its version"),
            (Path.Combine(servers.Folder, "none"), null, "does not start"),
            (servers.Tools, Path.Combine(servers.Folder, "none"), "does not exist"),
        ])
        {
            var refusal = await Assert.ThrowsAsync<TenancyException>(() => servers.CreateCopy(tools, dumps).InspectAsync(move.Move, MoveCase.Token)).ConfigureAwait(false);
            Assert.Contains(reason, refusal.Message, StringComparison.Ordinal);
        }

        await move.AssertSourceWorksAsync().ConfigureAwait(false);
    }

    private async Task<MoveCase> FenceAsync()
    {
        var move = await servers.CreateAsync(between: true, isSmall: true).ConfigureAwait(false);
        await move.Copy.FenceAsync(move.Move, MoveCase.Token).ConfigureAwait(false);
        return move;
    }

    /// <summary>Makes a folder of tools in which one tool is a script. The script still tells a right version.</summary>
    private async Task<string> WriteToolAsync(string tool, string script)
    {
        var folder = Path.Combine(servers.Folder, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        foreach (var file in Directory.GetFiles(servers.Tools))
            File.CreateSymbolicLink(Path.Combine(folder, Path.GetFileName(file)), file);
        var path = Path.Combine(folder, tool);
        File.Delete(path);
        var version = script.Contains("PostgreSQL", StringComparison.Ordinal) || script == "exit 1" ? "" : $"[ \"$1\" = --version ] && echo '{tool} (PostgreSQL) 19.0' && exit 0\n";
        await File.WriteAllTextAsync(path, $"#!/bin/sh\nhere=$(dirname \"$0\")\n{version}{script}\n", MoveCase.Token).ConfigureAwait(false);
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return folder;
    }

    /// <summary>Holds a lock in the source, so a dump of it waits.</summary>
    private static async Task<NpgsqlConnection> LockAsync(MoveCase move)
    {
        var blocker = new NpgsqlConnection(move.From.AddressOf(move.Source, move.From.Control));
        await blocker.OpenAsync(MoveCase.Token).ConfigureAwait(false);
        using var hold = new NpgsqlCommand("begin; lock table public.notes", blocker);
        await hold.ExecuteNonQueryAsync(MoveCase.Token).ConfigureAwait(false);
        return blocker;
    }

    private static bool IsRunning(int id)
    {
        try
        {
            using var process = Process.GetProcessById(id);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static async Task StopAsync(CancellationTokenSource stop, Task copy)
    {
        await stop.CancelAsync().ConfigureAwait(false);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => copy).WaitAsync(Soon, MoveCase.Token).ConfigureAwait(false);
    }

    private static async Task WaitAsync(Func<Task<bool>> condition)
    {
        var start = TimeProvider.System.GetTimestamp();
        while (!await condition().ConfigureAwait(false))
        {
            Assert.True(TimeProvider.System.GetElapsedTime(start) < Soon, "The condition did not come true.");
            await Task.Delay(20, MoveCase.Token).ConfigureAwait(false);
        }
    }
}
