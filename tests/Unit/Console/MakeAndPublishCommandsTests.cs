using Larasharp.App.Bootstrap;
using Larasharp.App.Database.Seeders;
using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Console;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Drivers;
using Larasharp.Tests.Support.Core;
using Npgsql;
using System.Globalization;
using Xunit;

namespace Larasharp.Tests.Unit.Console;

public sealed class MakeAndPublishCommandsTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task MakeGeneratorsCreateMailNotificationPolicyMiddlewareSeederAndTests()
    {
        using var workspace = CreateGeneratorWorkspace();
        var kernel = Application.Configure().CreateConsole(workspace.Root);

        Assert.Equal(0, await RunAsync(kernel, ["make:mail", "Billing", "InvoiceSent"]));
        Assert.Equal(0, await RunAsync(kernel, ["make:notification", "Billing", "PaymentFailed"]));
        Assert.Equal(0, await RunAsync(kernel, ["make:policy", "Billing", "Invoice"]));
        Assert.Equal(0, await RunAsync(kernel, ["make:middleware", "RequestTiming"]));
        Assert.Equal(0, await RunAsync(kernel, ["make:seeder", "Invoice"]));
        Assert.Equal(0, await RunAsync(kernel, ["make:test", "Checkout"]));
        Assert.Equal(0, await RunAsync(kernel, ["make:test", "Money", "--unit"]));

        Assert.Contains("namespace DemoApp.App.Modules.Billing.Mail;",
            await File.ReadAllTextAsync(Path.Combine(workspace.Root, "app/Modules/Billing/Mail/InvoiceSentMail.cs"), Token), StringComparison.Ordinal);
        Assert.Contains("namespace DemoApp.App.Modules.Billing.Notifications;",
            await File.ReadAllTextAsync(Path.Combine(workspace.Root, "app/Modules/Billing/Notifications/PaymentFailedNotification.cs"), Token), StringComparison.Ordinal);
        Assert.Contains("namespace DemoApp.App.Modules.Billing.Policies;",
            await File.ReadAllTextAsync(Path.Combine(workspace.Root, "app/Modules/Billing/Policies/InvoicePolicy.cs"), Token), StringComparison.Ordinal);
        Assert.Contains("namespace DemoApp.App.Http.Middleware;",
            await File.ReadAllTextAsync(Path.Combine(workspace.Root, "app/Http/Middleware/RequestTimingMiddleware.cs"), Token), StringComparison.Ordinal);
        Assert.Contains("namespace DemoApp.App.Database.Seeders;",
            await File.ReadAllTextAsync(Path.Combine(workspace.Root, "database/seeders/InvoiceSeeder.cs"), Token), StringComparison.Ordinal);
        Assert.Contains("namespace DemoApp.Tests.Feature;",
            await File.ReadAllTextAsync(Path.Combine(workspace.Root, "tests/Feature/CheckoutTests.cs"), Token), StringComparison.Ordinal);
        Assert.Contains("namespace DemoApp.Tests.Unit;",
            await File.ReadAllTextAsync(Path.Combine(workspace.Root, "tests/Unit/MoneyTests.cs"), Token), StringComparison.Ordinal);
    }

    [Fact]
    public async Task MakeGeneratorsStripDuplicateSuffixesAndUnknownOptionsNameFlag()
    {
        using var workspace = CreateGeneratorWorkspace();
        var kernel = Application.Configure().CreateConsole(workspace.Root);

        string[][] commands =
        [
            ["make:policy", "OrdersModule", "OrderPolicy"],
            ["make:mail", "Orders", "OrderReceiptMail"],
            ["make:notification", "Orders", "OrderShippedNotification"],
            ["make:middleware", "RequestTimingMiddleware"],
            ["make:seeder", "OrderSeeder"],
            ["make:command", "OrdersSummaryCommand"],
            ["make:provider", "OrdersServiceProvider"],
            ["make:job", "Orders", "ProcessOrderJob"],
            ["make:channel", "Orders", "OrderUpdatesChannel"],
            ["make:validator", "Orders", "UpdateOrderValidator"],
            ["make:controller", "Orders", "CreateOrderController"],
            ["make:test", "CheckoutTests"],
            ["make:test", "MoneyTest", "--unit"],
        ];
        foreach (var command in commands)
            Assert.Equal(0, await RunAsync(kernel, command));

        string[] expectedFiles =
        [
            "app/Modules/Orders/Policies/OrderPolicy.cs",
            "app/Modules/Orders/Mail/OrderReceiptMail.cs",
            "app/Modules/Orders/Notifications/OrderShippedNotification.cs",
            "app/Http/Middleware/RequestTimingMiddleware.cs",
            "database/seeders/OrderSeeder.cs",
            "app/Console/Commands/OrdersSummaryCommand.cs",
            "app/Providers/OrdersServiceProvider.cs",
            "app/Modules/Orders/Jobs/ProcessOrderJob.cs",
            "app/Modules/Orders/Channels/OrderUpdatesChannel.cs",
            "app/Modules/Orders/Http/Validators/UpdateOrderValidator.cs",
            "app/Modules/Orders/Http/Controllers/CreateOrderController.cs",
            "tests/Feature/CheckoutTests.cs",
            "tests/Unit/MoneyTests.cs",
        ];
        foreach (var path in expectedFiles)
            Assert.True(File.Exists(Path.Combine(workspace.Root, path)), path);

        var validatorSource = await File.ReadAllTextAsync(
            Path.Combine(workspace.Root, "app/Modules/Orders/Http/Validators/UpdateOrderValidator.cs"), Token);
        Assert.Contains("using Larasharp.Framework.Validation;", validatorSource, StringComparison.Ordinal);
        Assert.DoesNotContain("FluentValidation", validatorSource, StringComparison.Ordinal);
        Assert.Contains(": Validator<UpdateOrderRequest>", validatorSource, StringComparison.Ordinal);
        Assert.Contains("protected override void Rules(RuleBuilder<UpdateOrderRequest> rules)", validatorSource, StringComparison.Ordinal);

        using var badOut = new StringWriter(CultureInfo.InvariantCulture);
        using var badErr = new StringWriter(CultureInfo.InvariantCulture);
        Assert.Equal(1, await kernel.RunAsync(["make:controller", "Orders", "ReadItem", "--module=Orders"], badOut, badErr, null, Token));
        Assert.Contains("--module", badErr.ToString(), StringComparison.Ordinal);
        Assert.Contains("help make:controller", badErr.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task MakeMcpGeneratorsCreatePrimitivesInTheMcpFolder()
    {
        using var workspace = CreateGeneratorWorkspace();
        var kernel = Application.Configure().CreateConsole(workspace.Root);
        Assert.Equal(0, await RunAsync(kernel, ["make:mcp-tool", "Orders", "FindOrderTool"]));
        Assert.Equal(0, await RunAsync(kernel, ["make:mcp-resource", "Orders", "OrderResource"]));
        Assert.Equal(0, await RunAsync(kernel, ["make:mcp-prompt", "Orders", "SummarizeOrder"]));

        var folder = Path.Combine(workspace.Root, "app/Modules/Orders/Mcp");
        Assert.Equal(
            ["FindOrderInput.cs", "FindOrderInputValidator.cs", "FindOrderJson.cs", "FindOrderTool.cs", "OrderResource.cs", "SummarizeOrderPrompt.cs"],
            Directory.GetFiles(folder).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        var tool = await File.ReadAllTextAsync(Path.Combine(folder, "FindOrderTool.cs"), Token);
        Assert.Contains("namespace DemoApp.App.Modules.Orders.Mcp;", tool, StringComparison.Ordinal);
        Assert.Contains("[McpTool(\"find-order\"", tool, StringComparison.Ordinal);
        Assert.Contains("\"orders://order/{id}\"", await File.ReadAllTextAsync(Path.Combine(folder, "OrderResource.cs"), Token), StringComparison.Ordinal);
    }

    private static TempWorkspace CreateGeneratorWorkspace()
    {
        var workspace = new TempWorkspace();
        workspace.WriteFile("app/DemoApp.App.csproj", """
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup><RootNamespace>DemoApp.App</RootNamespace></PropertyGroup>
            </Project>
            """);
        workspace.WriteFile("tests/DemoApp.Tests.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><RootNamespace>DemoApp.Tests</RootNamespace></PropertyGroup>
            </Project>
            """);
        return workspace;
    }

    [Fact]
    public async Task RouteListPrintsRegisteredRoutesWithFilteringAndJsonOutput()
    {
        using var workspace = new TempWorkspace();
        var emptyKernel = Application.Configure().CreateConsole(workspace.Root);
        using var emptyOut = new StringWriter(CultureInfo.InvariantCulture);
        using var emptyErr = new StringWriter(CultureInfo.InvariantCulture);
        Assert.Equal(0, await emptyKernel.RunAsync(["route:list"], emptyOut, emptyErr, null, Token));
        Assert.Contains("No routes registered.", emptyOut.ToString(), StringComparison.Ordinal);

        var routedDefinition = ApplicationDefinition.Create(typeof(Application).Assembly)
            .WithRouting(api: web =>
            {
                web.MapGet("/v1/orders", () => Results.Ok());
                web.MapPost("/v1/orders", () => Results.StatusCode(StatusCodes.Status201Created));
            });
        var routedKernel = routedDefinition.CreateConsole(workspace.Root);

        using var listOut = new StringWriter(CultureInfo.InvariantCulture);
        using var listErr = new StringWriter(CultureInfo.InvariantCulture);
        Assert.Equal(0, await routedKernel.RunAsync(["route:list", "--method=POST", "--path=orders"], listOut, listErr, null, Token));
        Assert.Contains("POST", listOut.ToString(), StringComparison.Ordinal);
        Assert.Contains("/v1/orders", listOut.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("GET", listOut.ToString(), StringComparison.Ordinal);

        using var jsonOut = new StringWriter(CultureInfo.InvariantCulture);
        using var jsonErr = new StringWriter(CultureInfo.InvariantCulture);
        Assert.Equal(0, await routedKernel.RunAsync(["route:list", "--json"], jsonOut, jsonErr, null, Token));
        Assert.Contains("\"method\":\"GET\"", jsonOut.ToString(), StringComparison.Ordinal);
        Assert.Contains("\"method\":\"POST\"", jsonOut.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ConfigPublishAndLangPublishSupportSelectionSkipAndForce()
    {
        using var workspace = new TempWorkspace();
        workspace.WriteFile("app/DemoApp.App.csproj", """
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup><RootNamespace>DemoApp.App</RootNamespace></PropertyGroup>
            </Project>
            """);
        var kernel = Application.Configure().CreateConsole(workspace.Root);

        using var listOut = new StringWriter(CultureInfo.InvariantCulture);
        using var listErr = new StringWriter(CultureInfo.InvariantCulture);
        Assert.Equal(0, await kernel.RunAsync(["config:publish"], listOut, listErr, null, Token));
        Assert.Contains("broadcasting", listOut.ToString(), StringComparison.Ordinal);

        Assert.Equal(0, await RunAsync(kernel, ["config:publish", "broadcasting"]));
        var broadcastFile = Path.Combine(workspace.Root, "config", "BroadcastingConfig.cs");
        Assert.Contains("namespace DemoApp.App.Config;", await File.ReadAllTextAsync(broadcastFile, Token), StringComparison.Ordinal);

        await File.WriteAllTextAsync(broadcastFile, "// custom", Token);
        using var skipOut = new StringWriter(CultureInfo.InvariantCulture);
        using var skipErr = new StringWriter(CultureInfo.InvariantCulture);
        Assert.Equal(0, await kernel.RunAsync(["config:publish", "broadcasting"], skipOut, skipErr, null, Token));
        Assert.Contains("Skipped existing", skipOut.ToString(), StringComparison.Ordinal);
        Assert.Equal("// custom", await File.ReadAllTextAsync(broadcastFile, Token));

        Assert.Equal(0, await RunAsync(kernel, ["config:publish", "--all", "--force"]));
        Assert.True(File.Exists(Path.Combine(workspace.Root, "config", "EncryptionConfig.cs")));
        Assert.True(File.Exists(Path.Combine(workspace.Root, "config", "HashingConfig.cs")));
        Assert.True(File.Exists(Path.Combine(workspace.Root, "config", "TelemetryConfig.cs")));
        Assert.Contains("BroadcastingConfig", await File.ReadAllTextAsync(broadcastFile, Token), StringComparison.Ordinal);

        Assert.Equal(1, await RunAsync(kernel, ["config:publish", "unknown"]));

        Assert.Equal(0, await RunAsync(kernel, ["lang:publish"]));
        var httpLang = Path.Combine(workspace.Root, "lang", "en", "http.json");
        Assert.True(File.Exists(httpLang));
        Assert.True(File.Exists(Path.Combine(workspace.Root, "lang", "en", "http-validation.json")));
        Assert.True(File.Exists(Path.Combine(workspace.Root, "lang", "en", "cli.txt")));
        var texts = await File.ReadAllLinesAsync(Path.Combine(workspace.Root, "lang", "en", "runtime.txt"), Token);
        Assert.Contains("migrate Apply outstanding migrations.", texts);
        Assert.Contains("failed Runtime command failed. Check configuration, permissions and service availability. Check the application log if available.", texts);

        await File.WriteAllTextAsync(httpLang, "{}", Token);
        using var langSkipOut = new StringWriter(CultureInfo.InvariantCulture);
        using var langSkipErr = new StringWriter(CultureInfo.InvariantCulture);
        Assert.Equal(0, await kernel.RunAsync(["lang:publish"], langSkipOut, langSkipErr, null, Token));
        Assert.Contains("Skipped existing", langSkipOut.ToString(), StringComparison.Ordinal);
        Assert.Equal("{}", await File.ReadAllTextAsync(httpLang, Token));

        Assert.Equal(0, await RunAsync(kernel, ["lang:publish", "--force"]));
        Assert.Contains("not_found", await File.ReadAllTextAsync(httpLang, Token), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ApplicationDefinitionEntryPointAndDatabaseSeederRunCleanly()
    {
        using var workspace = new TempWorkspace();
        var root = ProjectRoot.Find(AppContext.BaseDirectory);
        File.Copy(Path.Combine(root, ".env.example"), Path.Combine(workspace.Root, ".env.example"));
        EnvironmentFile.Initialize(workspace.Root);

        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        var exit = await Application.Configure().RunConsoleAsync(
            ["about"],
            workingDirectory: workspace.Root,
            output: output,
            error: error,
            input: TextReader.Null,
            cancellationToken: Token);
        Assert.Equal(0, exit);
        Assert.Contains("Larasharp", output.ToString(), StringComparison.Ordinal);
        Assert.Empty(error.ToString());

        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        var cancelledExit = await Application.Configure().RunConsoleAsync(
            ["about"],
            workingDirectory: workspace.Root,
            output: TextWriter.Null,
            error: TextWriter.Null,
            input: TextReader.Null,
            cancellationToken: cancelled.Token);
        Assert.Equal(CommandExitCodes.Interrupted, cancelledExit);

        var seeder = new DatabaseSeeder();
        var source = NpgsqlDataSource.Create("Host=localhost;Database=test;Username=test;Password=test");
        await using (source.ConfigureAwait(true))
        {
            var connection = new DatabaseConnection("test", new PostgresDatabaseDriver(), source, ownsSources: false);
            await using (connection.ConfigureAwait(true))
                await seeder.SeedAsync(connection, Token);
        }
    }

    private static async Task<int> RunAsync(Larasharp.Framework.Bootstrap.Console.ConsoleKernel kernel, string[] args)
    {
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        return await kernel.RunAsync(args, output, error, null, Token).ConfigureAwait(false);
    }
}
