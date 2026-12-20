namespace Larasharp.Installer;

internal static class InstallerApp
{
    internal delegate Task<int> CommandRunner(string fileName, string[] arguments, string workingDirectory, TextWriter output, TextWriter error);

    public static Task<int> RunAsync(
        string[] args,
        TextReader input,
        TextWriter output,
        TextWriter error,
        string workingDirectory,
        bool interactive,
        CommandRunner? runner = null) =>
        ExecuteAsync(args, input, output, error, workingDirectory, interactive, runner ?? ProcessRunner.RunAsync);

    private static async Task<int> ExecuteAsync(
        string[] args,
        TextReader input,
        TextWriter output,
        TextWriter error,
        string workingDirectory,
        bool interactive,
        CommandRunner runner)
    {
        try
        {
            var parsed = InstallerParser.Parse(args);
            if (parsed.Kind == InstallerParser.CommandKind.Help)
            {
                await WriteHelpAsync(output).ConfigureAwait(false);
                return 0;
            }
            if (parsed.Kind == InstallerParser.CommandKind.Version)
            {
                await output.WriteLineAsync($"Larasharp Installer {InstallerOptions.DefaultVersion()}").ConfigureAwait(false);
                return 0;
            }

            var options = await InstallerParser.PromptMissingAsync(parsed.Options, input, output, interactive).ConfigureAwait(false);
            var (directory, ns) = ProjectScaffolder.ResolveTarget(workingDirectory, options.Target);
            await output.WriteLineAsync($"Creating Larasharp application '{ns}' in {directory}...").ConfigureAwait(false);
            await ProjectScaffolder.ScaffoldAsync(directory, ns, options).ConfigureAwait(false);

            if (!options.NoInstall && await runner("dotnet", ["restore"], directory, output, error).ConfigureAwait(false) != 0)
                return 1;
            if (options.InitializeGit && await InitializeGitAsync(options.Branch, directory, output, error, runner).ConfigureAwait(false) != 0)
                return 1;

            await WriteNextStepsAsync(options.Target, output).ConfigureAwait(false);
            return 0;
        }
        catch (Exception exception) when (exception is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            await error.WriteLineAsync(exception.Message).ConfigureAwait(false);
            return 1;
        }
    }

    private static async Task<int> InitializeGitAsync(string branch, string directory, TextWriter output, TextWriter error, CommandRunner runner)
    {
        if (await runner("git", ["init", "-q", "-b", branch], directory, output, error).ConfigureAwait(false) != 0)
            return 1;
        if (await runner("git", ["add", "-A"], directory, output, error).ConfigureAwait(false) != 0)
            return 1;
        return await runner("git", ["commit", "-q", "-m", "Initial Larasharp application"], directory, output, error).ConfigureAwait(false);
    }

    private static async Task WriteHelpAsync(TextWriter output)
    {
        await output.WriteLineAsync(
            """
            Larasharp Installer

            Usage:
              larasharp new <name> [options]
              larasharp --version
              larasharp --help

            Options:
              --database, --db <postgres|none>         Database driver (default: postgres)
              --cache <array|database|redis>           Cache store (default: array)
              --queue <sync|database|redis>            Queue connection (default: sync)
              --mail <log|array|smtp|sendgrid>         Mail driver (default: log)
              --git                                    Initialize a Git repository
              --branch <name>                          Initial Git branch (default: main)
              --framework-version <version>            Larasharp NuGet package version
              --source <path-or-url>                   Extra NuGet package source
              --no-install                             Skip running dotnet restore
              -f, --force                              Overwrite a non-empty target directory
              -n, --no-interaction                     Do not ask any interactive questions
              -h, --help                               Display help
              -V, --version                            Display installer version
            """).ConfigureAwait(false);
    }

    private static async Task WriteNextStepsAsync(string target, TextWriter output)
    {
        await output.WriteLineAsync().ConfigureAwait(false);
        await output.WriteLineAsync("Application ready! Build something amazing.").ConfigureAwait(false);
        if (target != ".")
            await output.WriteLineAsync($"  cd {target}").ConfigureAwait(false);
        await output.WriteLineAsync("  dotnet run --project app -- serve").ConfigureAwait(false);
        await output.WriteLineAsync("  dotnet test").ConfigureAwait(false);
    }
}
