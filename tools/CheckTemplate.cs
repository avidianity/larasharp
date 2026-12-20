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
        Run(folder, 0, "run", "--no-build", "--project", "tests");
        var host = "app";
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
            CheckGeneratedApplication(folder, host);
        }
    }
}
finally
{
    sandbox.Delete(recursive: true);
}

void CheckGeneratedApplication(string folder, string host)
{
    foreach (var command in new[] { "make:provider Audit", "make:command ReadTotals", "make:job Demo SyncTotals", "make:module Demo", "make:event Demo Changed",
        "make:listener Demo Observe Changed", "make:endpoint Demo ReadItem" })
    {
        Run(folder, 0, ["run", "--no-build", "--project", host, "--", .. command.Split(' ')]);
    }
    File.WriteAllText(Path.Combine(folder, "app", "Modules", "Demo", "ProbeModule.cs"), """
        using Cedar.Framework.Foundation.Contracts;

        namespace Cedar.App.Modules.Demo;

        internal sealed class ProbeModule : IModule
        {
            public bool BootedAfterMapping { get; private set; }
            private bool mapped;

            public void Register(IServiceCollection services) => services.AddSingleton(this);

            public void MapEndpoints(IEndpointRouteBuilder routes)
            {
                ArgumentNullException.ThrowIfNull(routes);
                mapped = true;
            }

            public Task BootAsync(IServiceProvider services, CancellationToken cancellationToken)
            {
                if (services.GetServices<ProbeModule>().Single() != this)
                    throw new InvalidOperationException("Module registered a different instance.");
                BootedAfterMapping = mapped;
                if (!mapped)
                    System.Console.WriteLine(GetType().FullName);
                return Task.CompletedTask;
            }
        }
        """);
    File.WriteAllText(Path.Combine(folder, "tests", "GeneratedRouteTests.cs"), """
        using Cedar.Framework.Http.Routing;

        using Cedar.Tests.Support.Http;
        using Xunit;

        namespace Cedar.Tests;

        public sealed class GeneratedRouteTests
        {
            [Fact]
            public async Task ValidatesGeneratedRoute()
            {
                await using var app = TestApi.Create(new ApplicationBuilderOptions());
                using var client = await app.StartClientAsync();
                Assert.True(app.Service<Cedar.App.Modules.Demo.ProbeModule>().BootedAfterMapping);
                using var response = await client.GetPathAsync("/v1/demo/read-item/" + Guid.Empty);
                Assert.Equal(System.Net.HttpStatusCode.UnprocessableEntity, response.StatusCode);
            }
        }
        """);
    Run(folder, 0, "build", "--no-restore", "--disable-build-servers");
    if (args.Contains("--codeint", StringComparer.Ordinal))
    {
        CheckExtensions(folder);
    }
    var commandOutput = Run(folder, 0, "run", "--no-build", "--project", host, "--", "app:read-totals");
    if (commandOutput.Split("Cedar.App.Modules.Demo.ProbeModule", StringSplitOptions.None).Length != 2)
        throw new InvalidDataException("Expected exactly one console module boot.");
    var listeners = Run(folder, 0, "run", "--no-build", "--project", host, "--", "event:list");
    if (!listeners.Contains("Demo.Listeners.Observe", StringComparison.Ordinal))
        throw new InvalidDataException("Generated listener was not registered.");
    Run(folder, 0, "run", "--no-build", "--project", "tests",
        "--", "-class", "Cedar.Tests.GeneratedRouteTests");
}

static void CheckExtensions(string folder)
{
    foreach (var (tool, arguments) in new[]
    {
        ("git", "init --quiet"), ("git", "add --all"), ("codeint", "check --ignore-baseline --format text"),
    })
    {
        var start = new ProcessStartInfo(tool, arguments) { WorkingDirectory = folder, UseShellExecute = false };
        using var command = Process.Start(start) ?? throw new InvalidOperationException(tool);
        command.WaitForExit();
        if (command.ExitCode != 0)
            throw new InvalidOperationException($"{tool} failed with exit code {command.ExitCode}.");
    }
}

static void CheckFiles(string folder, string name)
{
    string[] required =
    [
        name + ".slnx", ".env.example", "codeint.yaml", "app/" + name + ".App.csproj",
        "framework/" + name + ".Framework.csproj", "tests/" + name + ".Tests.csproj",
        "routes/ApiRoutes.cs", "routes/ConsoleRoutes.cs", "config/AppConfig.cs",
    ];
    foreach (var entry in required)
    {
        if (!File.Exists(Path.Combine(folder, entry)))
            throw new InvalidDataException($"Missing template file {entry}.");
    }
    foreach (var entry in new[] { ".env", "src", "tools", ".git", ".template.config" })
    {
        if (Path.Exists(Path.Combine(folder, entry)))
            throw new InvalidDataException($"Unexpected template entry {entry}.");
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
