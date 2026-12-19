#:property PublishAot=false

using System.Diagnostics;

var root = Directory.GetCurrentDirectory();
var sandbox = Directory.CreateTempSubdirectory("Template checks ");
try
{
    Run(root, 0, "new", "install", root);
    foreach (var name in new[] { "Cedar", "Harbor" })
    {
        var folder = Path.Combine(sandbox.FullName, name);
        Run(root, 0, "new", "larasharp", "-n", name, "-o", folder, "--no-update-check");
        CheckFiles(folder, name);
        Run(folder, 0, "restore", "--locked-mode");
        Run(folder, 0, "build", "--no-restore", "--disable-build-servers");
        Run(folder, 0, "run", "--no-build", "--project", Path.Combine("tests", name + ".Tests"));
        var host = Path.Combine("src", name + ".Host");
        Run(folder, 0, "run", "--no-build", "--project", host, "--", "env:init");
        Run(folder, 0, "run", "--no-build", "--project", host, "--", "about");
        Run(folder, 0, "run", "--no-build", "--project", host, "--", "contract:check");
        var commands = Run(folder, 0, "run", "--no-build", "--project", host, "--", "list");
        if (!commands.Contains("serve ", StringComparison.Ordinal))
        {
            throw new InvalidDataException("The command list is missing serve.");
        }
        Run(folder, 1, "run", "--no-build", "--project", host, "--", "invalid");
        if (name == "Cedar")
        {
            foreach (var command in new[] { "make:module Demo", "make:event Demo Changed",
                "make:listener Demo Observe Changed", "make:endpoint Demo ReadItem" })
            {
                Run(folder, 0, ["run", "--no-build", "--project", host, "--", .. command.Split(' ')]);
            }
            File.WriteAllText(Path.Combine(folder, "tests", "Cedar.Tests", "GeneratedRouteTests.cs"), """
                using Cedar.Host.Http;
                using Cedar.Host.Modules.Demo.V1;
                using Cedar.Tests.Http;
                using Xunit;

                namespace Cedar.Tests;

                public sealed class GeneratedRouteTests
                {
                    [Fact]
                    public async Task ValidatesGeneratedRoute()
                    {
                        await using var app = TestApi.Create(new ApiSetup { Services = ReadItem.Register, Routes = ReadItem.Map });
                        using var client = await app.StartClientAsync();
                        using var response = await client.GetPathAsync("/v1/demo/read-item/" + Guid.Empty);
                        Assert.Equal(System.Net.HttpStatusCode.UnprocessableEntity, response.StatusCode);
                    }
                }
                """);
            Run(folder, 0, "build", "--no-restore", "--disable-build-servers");
            var listeners = Run(folder, 0, "run", "--no-build", "--project", host, "--", "event:list");
            if (!listeners.Contains("Demo.Listeners.Observe", StringComparison.Ordinal))
                throw new InvalidDataException("Generated listener was not registered.");
            Run(folder, 0, "run", "--no-build", "--project", Path.Combine("tests", "Cedar.Tests"),
                "--", "-class", "Cedar.Tests.GeneratedRouteTests");
        }
    }
}
finally
{
    sandbox.Delete(recursive: true);
}

static void CheckFiles(string folder, string name)
{
    if (!File.Exists(Path.Combine(folder, name + ".slnx")) ||
        !File.Exists(Path.Combine(folder, ".env.example")) ||
        File.Exists(Path.Combine(folder, ".env")) ||
        Directory.Exists(Path.Combine(folder, "tools")) ||
        Directory.Exists(Path.Combine(folder, ".git")) ||
        Directory.Exists(Path.Combine(folder, ".template.config")))
    {
        throw new InvalidDataException($"Unexpected project layout in {folder}.");
    }

    foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
    {
        if (Path.GetRelativePath(folder, file).Contains("larasharp", StringComparison.OrdinalIgnoreCase) ||
            File.ReadAllText(file).Contains("larasharp", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException($"Template name left in {file}.");
        }
    }
}

string Run(string folder, int expected, params string[] arguments)
{
    var start = new ProcessStartInfo("dotnet")
    {
        WorkingDirectory = folder,
        UseShellExecute = false,
        RedirectStandardOutput = true
    };
    start.Environment["DOTNET_CLI_HOME"] = Path.Combine(sandbox.FullName, "home");
    foreach (var argument in arguments)
    {
        start.ArgumentList.Add(argument);
    }

    using var command = Process.Start(start) ?? throw new InvalidOperationException("Cannot start dotnet.");
    var output = command.StandardOutput.ReadToEnd();
    Console.Write(output);
    command.WaitForExit();
    if (command.ExitCode != expected)
    {
        throw new InvalidOperationException($"dotnet {arguments[0]} returned {command.ExitCode}, expected {expected}.");
    }
    return output;
}
