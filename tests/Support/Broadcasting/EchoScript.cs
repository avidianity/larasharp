using Larasharp.Framework.Console;
using System.Diagnostics;
using Xunit;

namespace Larasharp.Tests.Support.Broadcasting;

/// <summary>Runs a script of <c>tests/Interop/Echo</c>, which uses the real Laravel Echo client in Node.</summary>
internal static class EchoScript
{
    private static readonly string Folder = Path.Combine(ProjectRoot.Find(AppContext.BaseDirectory), "tests", "Interop", "Echo");

    /// <summary>Skips the test without Node or its packages, or fails it when the environment requires the client.</summary>
    internal static void RequirePrerequisites()
    {
        var hasNode = FindNode() is not null;
        var hasPackages = Directory.Exists(Path.Combine(Folder, "node_modules"));
        if (hasNode && hasPackages)
            return;

        var reason = $"Echo interop prerequisites missing (node={(hasNode ? "found" : "missing")}, node_modules={(hasPackages ? "found" : "missing")}). "
            + "Install Node 26 and run 'npm ci --prefix tests/Interop/Echo'.";
        if (string.Equals(Environment.GetEnvironmentVariable("CI"), "true", StringComparison.OrdinalIgnoreCase)
            || string.Equals(Environment.GetEnvironmentVariable("LARASHARP_REQUIRE_ECHO_INTEROP"), "1", StringComparison.Ordinal))
            Assert.Fail(reason);
        Assert.Skip(reason);
    }

    internal static async Task<(int ExitCode, string Stdout, string Stderr)> RunAsync(
        string script, IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken cancellationToken)
    {
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo(FindNode()!, [Path.Combine(Folder, script), .. arguments])
            {
                WorkingDirectory = Folder,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            },
        };
        process.Start();
        var stdout = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderr = process.StandardError.ReadToEndAsync(cancellationToken);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(timeout);
        try
        {
            await process.WaitForExitAsync(limit.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            throw;
        }

        return (process.ExitCode, await stdout.ConfigureAwait(false), await stderr.ConfigureAwait(false));
    }

    private static string? FindNode() =>
        (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(static folder => Path.Combine(folder, OperatingSystem.IsWindows() ? "node.exe" : "node"))
            .FirstOrDefault(File.Exists);
}
