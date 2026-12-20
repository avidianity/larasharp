#:property PublishAot=false

using System.Diagnostics;

var root = Directory.GetCurrentDirectory();
var sandbox = Directory.CreateTempSubdirectory("Template checks ");
try
{
    Run(root, 0, "new", "install", root);
    foreach (var (input, name) in new[] { ("Cedar", "Cedar"), ("Harbor-App", "HarborApp") })
    {
        var folder = Path.Combine(sandbox.FullName, name);
        Run(root, 0, "new", "larasharp", "-n", input, "-o", folder, "--no-update-check");
        CheckFiles(folder, name);
        WriteEmptyHostTest(folder, name);
        Run(folder, 0, "restore", "--locked-mode");
        Run(folder, 0, "build", "--no-restore", "--disable-build-servers");
        Run(folder, 0, "run", "--no-build", "--project", "tests");
        var host = "app";
        CheckEmptyApi(folder);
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

static void WriteEmptyHostTest(string folder, string name) =>
    File.WriteAllText(Path.Combine(folder, "tests", "EmptyHostTests.cs"), $$"""
        using {{name}}.App.Bootstrap;
        using {{name}}.Framework.Console;
        using {{name}}.Tests.Support.Http;
        using Xunit;

        namespace {{name}}.Tests;

        public sealed class EmptyHostTests
        {
            [Fact]
            public async Task NoImplicitRoutes()
            {
                var root = ProjectRoot.Find(AppContext.BaseDirectory);
                EnvironmentFile.Initialize(root);
                try
                {
                    await using var app = Application.Create(["--urls", "http://127.0.0.1:0"], root);
                    using var client = await app.StartClientAsync();
                    Assert.Empty(app.Services.GetRequiredService<EndpointDataSource>().Endpoints);
                    Assert.Null(app.Services.GetService<{{name}}.Framework.OpenApi.OpenApiSettings>());
                    foreach (var path in new[] { "/", "/health", "/health/ready", "/openapi/v1.json", "/files/probe" })
                    {
                        using var response = await client.GetPathAsync(path);
                        Assert.Equal(System.Net.HttpStatusCode.NotFound, response.StatusCode);
                    }
                }
                finally
                {
                    File.Delete(Path.Combine(root, ".env"));
                }
            }
        }
        """);

static void CheckEmptyApi(string folder)
{
    var path = Path.Combine(folder, "contract", "openapi.json");
    using var document = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(path));
    if (document.RootElement.GetProperty("paths").EnumerateObject().Any())
        throw new InvalidDataException("Fresh applications must have an empty API contract.");
}

void CheckGeneratedApplication(string folder, string host)
{
    File.Delete(Path.Combine(folder, "tests", "EmptyHostTests.cs"));
    foreach (var command in new[] { "make:provider Audit", "make:command ReadTotals", "make:module Demo", "make:job Demo SyncTotals", "make:event Demo Changed",
        "make:listener Demo Observe Changed", "make:controller Demo ReadItem" })
    {
        Run(folder, 0, ["run", "--no-build", "--project", host, "--", .. command.Split(' ')]);
    }
    var module = Path.Combine(folder, "app", "Modules", "Demo", "DemoModule.cs");
    if (!File.ReadAllText(module).Contains("class DemoModule : IModule", StringComparison.Ordinal))
        throw new InvalidDataException("Expected a generated module provider.");
    File.WriteAllText(module, """
        using Cedar.Framework.Foundation.Contracts;

        namespace Cedar.App.Modules.Demo;

        internal sealed class DemoModule : IModule
        {
            public bool Booted { get; private set; }
            public void Register(IServiceCollection services) => services.AddSingleton(this);

            public Task BootAsync(IServiceProvider services, CancellationToken cancellationToken)
            {
                if (services.GetServices<DemoModule>().Single() != this)
                    throw new InvalidOperationException("Module registered a different instance.");
                Booted = true;
                if (services.GetService<IWebHostEnvironment>() is null)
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
                Assert.True(app.Service<Cedar.App.Modules.Demo.DemoModule>().Booted);
                using var response = await client.GetPathAsync("/demo/read-item/" + Guid.Empty);
                Assert.Equal(System.Net.HttpStatusCode.UnprocessableEntity, response.StatusCode);
            }
        }
        """);
    Run(folder, 0, "build", "--no-restore", "--disable-build-servers");
    if (args.Contains("--codeint", StringComparer.Ordinal))
    {
        CheckExtensions(folder);
    }
    Run(folder, 0, "run", "--no-build", "--project", host, "--", "contract:generate");
    Run(folder, 0, "run", "--no-build", "--project", host, "--", "contract:check");
    CheckControllerContract(folder);
    var commandOutput = Run(folder, 0, "run", "--no-build", "--project", host, "--", "app:read-totals");
    if (commandOutput.Split("Cedar.App.Modules.Demo.DemoModule", StringSplitOptions.None).Length != 2)
        throw new InvalidDataException("Expected exactly one console module boot.");
    var listeners = Run(folder, 0, "run", "--no-build", "--project", host, "--", "event:list");
    if (!listeners.Contains("Demo.Listeners.Observe", StringComparison.Ordinal))
        throw new InvalidDataException("Generated listener was not registered.");
    Run(folder, 0, "run", "--no-build", "--project", "tests",
        "--", "-class", "Cedar.Tests.GeneratedRouteTests", "-class", "Cedar.Tests.Feature.Modules.Demo.ReadItemTests",
        "-class", "Cedar.Tests.Architecture.HttpArchitectureTests", "-class", "Cedar.Tests.Architecture.ModuleLayoutTests");
}

static void CheckControllerContract(string folder)
{
    var path = Path.Combine(folder, "contract", "openapi.json");
    using var document = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(path));
    var paths = document.RootElement.GetProperty("paths");
    var route = paths.EnumerateObject().Single();
    if (route.Name != "/demo/read-item/{id}" || route.Value.EnumerateObject().Single().Name != "get")
        throw new InvalidDataException("Expected only the generated controller action in OpenAPI.");
    var action = route.Value.GetProperty("get");
    var parameter = action.GetProperty("parameters").EnumerateArray().Single();
    if (parameter.GetProperty("name").GetString() != "id" || parameter.GetProperty("in").GetString() != "path"
        || !parameter.GetProperty("required").GetBoolean() || parameter.GetProperty("schema").GetProperty("format").GetString() != "uuid")
        throw new InvalidDataException("The controller requires a UUID path parameter named id.");
    var responses = action.GetProperty("responses").EnumerateObject().Select(response => response.Name).Order();
    if (!responses.SequenceEqual(["422", "501"]))
        throw new InvalidDataException("Expected the validation and placeholder response status codes.");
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
        "routes/ApiRoutes.cs", "routes/ConsoleRoutes.cs", "config/AppConfig.cs", "docs/modules.md",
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
