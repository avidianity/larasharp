using System.ComponentModel;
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

        Process? process;
        try
        {
            process = Process.Start(start);
        }
        catch (Win32Exception exception)
        {
            await error.WriteLineAsync($"Failed to start '{fileName}': {exception.Message}").ConfigureAwait(false);
            return 1;
        }
        if (process is null)
        {
            await error.WriteLineAsync($"Failed to start '{fileName}'.").ConfigureAwait(false);
            return 1;
        }

        using (process)
        {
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
}
