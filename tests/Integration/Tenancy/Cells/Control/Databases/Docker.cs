using System.Diagnostics;

namespace Larasharp.Tests.Integration.Tenancy.Cells.Control.Databases;

/// <summary>Runs Docker, which also starts the services of the integration tests.</summary>
internal static class Docker
{
    internal const string Image = "postgres:19";

    internal static async Task<string> RunAsync(params string[] arguments)
    {
        var text = "";
        await ReadAsync(async output =>
        {
            using var reader = new StreamReader(output);
            text = await reader.ReadToEndAsync().ConfigureAwait(false);
        }, arguments).ConfigureAwait(false);
        return text.Trim();
    }

    /// <summary>Gives a test the output of a command as it comes.</summary>
    internal static async Task ReadAsync(Func<Stream, Task> read, params string[] arguments)
    {
        using var process = Process.Start(new ProcessStartInfo("docker", arguments) { RedirectStandardOutput = true, RedirectStandardError = true })!;
        var errors = process.StandardError.ReadToEndAsync();
        await read(process.StandardOutput.BaseStream).ConfigureAwait(false);
        await process.WaitForExitAsync().ConfigureAwait(false);
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"docker {arguments[0]} failed: {await errors.ConfigureAwait(false)}");
    }
}
