using System.Diagnostics;

namespace Larasharp.Installer;

internal static class ProcessRunner
{
    public static async Task<int> RunAsync(string fileName, string[] arguments, string workingDirectory, TextWriter output, TextWriter error)
    {
        var start = new ProcessStartInfo(fileName)
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var arg in arguments)
            start.ArgumentList.Add(arg);

        using var process = Process.Start(start)
            ?? throw new InvalidOperationException($"Failed to start '{fileName}'.");
        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync().ConfigureAwait(false);
        var stdout = await stdoutTask.ConfigureAwait(false);
        var stderr = await stderrTask.ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(stdout))
            await output.WriteAsync(stdout).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(stderr))
            await error.WriteAsync(stderr).ConfigureAwait(false);
        return process.ExitCode;
    }
}
