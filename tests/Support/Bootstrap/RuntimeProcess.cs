using System.Diagnostics;
using Larasharp.App.Bootstrap;
using Larasharp.Framework.Console;
using Xunit;

namespace Larasharp.Tests.Support.Bootstrap;

internal static class RuntimeProcess
{
    public static DirectoryInfo CreateWorkspace(string prefix)
    {
        var directory = Directory.CreateTempSubdirectory(prefix);
        var source = ProjectRoot.Find(AppContext.BaseDirectory);
        File.Copy(Path.Combine(source, ".env.example"), Path.Combine(directory.FullName, ".env.example"));
        return directory;
    }

    public static async Task<(int Exit, string Output)> ExecuteAsync(
        string root, string command, string target, params (string Key, string Value)[] environment)
    {
        var (exit, output, error) = await ExecuteStreamsAsync(root, [command], target, environment).ConfigureAwait(true);
        return (exit, output + error);
    }

    public static async Task<(int Exit, string Output, string Error)> ExecuteStreamsAsync(
        string root, string[] command, string target, params (string Key, string Value)[] environment)
    {
        var start = new ProcessStartInfo("dotnet")
        {
            ArgumentList = { typeof(Application).Assembly.Location },
            WorkingDirectory = root,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            Environment = { ["APP_ENV"] = target },
        };
        foreach (var argument in command)
            start.ArgumentList.Add(argument);
        foreach (var (key, value) in environment)
            start.Environment[key] = value;
        using var process = Process.Start(start)!;
        var token = TestContext.Current.CancellationToken;
        var output = process.StandardOutput.ReadToEndAsync(token);
        var error = process.StandardError.ReadToEndAsync(token);
        await process.WaitForExitAsync(token).ConfigureAwait(true);
        return (process.ExitCode, await output.ConfigureAwait(true), await error.ConfigureAwait(true));
    }
}
