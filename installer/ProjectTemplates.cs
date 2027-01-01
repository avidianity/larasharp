namespace Larasharp.Installer;

internal static class ProjectTemplates
{
    public static string Solution(string name) =>
        $"""
        <Solution>
          <Project Path="app/{name}.App.csproj" />
          <Project Path="tests/{name}.Tests.csproj" />
        </Solution>
        """;

    public static string BuildProps() =>
        """
        <Project>
          <PropertyGroup>
            <TargetFramework>net11.0</TargetFramework>
            <DefaultItemExcludes>$(DefaultItemExcludes);**/bin/**;**/obj/**</DefaultItemExcludes>
            <Nullable>enable</Nullable>
            <ImplicitUsings>enable</ImplicitUsings>
            <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
            <AnalysisLevel>latest-all</AnalysisLevel>
            <NoWarn>$(NoWarn);CA2007;CA1308</NoWarn>
          </PropertyGroup>
        </Project>
        """;

    private static IEnumerable<string> Packages(InstallerOptions options)
    {
        yield return "Larasharp.Bootstrap";
        yield return Package("AUTH_GUARD", "jwt");
        yield return Package("HASH_DRIVER", "bcrypt");
        if (options.Database != "none")
            yield return Package("DB_CONNECTION", options.DatabaseDriver);
        if (options.Cache != "array")
            yield return Package("CACHE_STORE", options.Cache);
        if (options.Queue != "sync")
            yield return Package("QUEUE_CONNECTION", options.Queue);
        if (options.Queue == "redis" && options.Database != "none")
            yield return Package("QUEUE_CONNECTION", "database");
    }

    private static string Package(string setting, string driver) =>
        Framework.Configuration.DriverPackages.Find(setting, driver)?.Package
        ?? throw new InvalidDataException($"No package for {setting}={driver}.");

    public static string PackagesProps(InstallerOptions options)
    {
        var escaped = System.Security.SecurityElement.Escape(options.FrameworkVersion);
        return $"""
        <Project>
          <PropertyGroup>
            <ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally>
          </PropertyGroup>
          <ItemGroup>
            {string.Join("\n    ", Packages(options).Select(package => $"<PackageVersion Include=\"{package}\" Version=\"{escaped}\" />"))}
            <PackageVersion Include="Larasharp.Testing" Version="{escaped}" />
            <PackageVersion Include="Larasharp.Testing.Runner" Version="{escaped}" />
            <PackageVersion Include="xunit.v3" Version="4.0.4" />
          </ItemGroup>
        </Project>
        """;
    }

    public static string AppProject(string name, InstallerOptions options) =>
        $"""
        <Project Sdk="Microsoft.NET.Sdk.Web">
          <PropertyGroup>
            <RootNamespace>{name}.App</RootNamespace>
            <AssemblyName>{name}.Host</AssemblyName>
            <UseAppHost>false</UseAppHost>
          </PropertyGroup>
          <ItemGroup>
            <Compile Include="../bootstrap/**/*.cs" Link="Bootstrap/%(RecursiveDir)%(Filename)%(Extension)" />
            <Compile Include="../config/**/*.cs" Link="Config/%(RecursiveDir)%(Filename)%(Extension)" />
            <Compile Include="../routes/**/*.cs" Link="Routes/%(RecursiveDir)%(Filename)%(Extension)" />
            <Compile Include="../database/seeders/**/*.cs" Link="Database/Seeders/%(RecursiveDir)%(Filename)%(Extension)" />
            <Compile Include="../database/tenant/seeders/**/*.cs" Link="Database/Tenant/Seeders/%(RecursiveDir)%(Filename)%(Extension)" />
            <InternalsVisibleTo Include="{name}.Tests" />
            {string.Join("\n    ", Packages(options).Select(static package => $"<PackageReference Include=\"{package}\" />"))}
            <Content Include="../.env.example" Link=".env.example" CopyToPublishDirectory="PreserveNewest" />
            <Content Include="../contract/*.json" Link="contract/%(Filename)%(Extension)" CopyToPublishDirectory="PreserveNewest" />
            <Content Include="../lang/en/*.*" Link="lang/en/%(Filename)%(Extension)" CopyToOutputDirectory="PreserveNewest" />
            <Content Include="../database/migrations/**/*.sql" Link="database/migrations/%(RecursiveDir)%(Filename)%(Extension)" CopyToOutputDirectory="PreserveNewest" />
            <Content Include="../database/queries/**/*.sql" Link="database/queries/%(RecursiveDir)%(Filename)%(Extension)" CopyToOutputDirectory="PreserveNewest" />
            <Content Include="../database/tenant/**/*.sql" Link="database/tenant/%(RecursiveDir)%(Filename)%(Extension)" CopyToOutputDirectory="PreserveNewest" />
          </ItemGroup>
        </Project>
        """;

    public static string TestsProject(string name) =>
        $"""
        <Project Sdk="Microsoft.NET.Sdk">
          <PropertyGroup>
            <OutputType>Exe</OutputType>
            <RootNamespace>{name}.Tests</RootNamespace>
          </PropertyGroup>
          <ItemGroup>
            <FrameworkReference Include="Microsoft.AspNetCore.App" />
            <PackageReference Include="xunit.v3" />
            <PackageReference Include="Larasharp.Testing" />
            <PackageReference Include="Larasharp.Testing.Runner" />
            <ProjectReference Include="../app/{name}.App.csproj" />
            <Using Include="Microsoft.AspNetCore.Builder" />
            <Using Include="Microsoft.AspNetCore.Http" />
            <Using Include="Microsoft.AspNetCore.Routing" />
            <Using Include="Microsoft.Extensions.DependencyInjection" />
            <Using Include="Microsoft.Extensions.Logging" />
            <Content Include="../contract/*.json" Link="contract/%(Filename)%(Extension)" CopyToOutputDirectory="PreserveNewest" />
            <Content Include="../database/migrations/**/*.sql" Link="database/migrations/%(RecursiveDir)%(Filename)%(Extension)" CopyToOutputDirectory="PreserveNewest" />
            <Content Include="../database/queries/**/*.sql" Link="database/queries/%(RecursiveDir)%(Filename)%(Extension)" CopyToOutputDirectory="PreserveNewest" />
            <Content Include="../database/tenant/**/*.sql" Link="database/tenant/%(RecursiveDir)%(Filename)%(Extension)" CopyToOutputDirectory="PreserveNewest" />
          </ItemGroup>
        </Project>
        """;

    public static string TestApiHelper(string name) =>
        $$"""
        using {{name}}.App.Bootstrap;
        using Larasharp.Framework.Bootstrap;
        using Larasharp.Framework.Console;
        using Larasharp.Framework.Testing;
        using Xunit;

        namespace {{name}}.Tests.Support.Http;

        internal static class TestApi
        {
            public static CancellationToken Cancellation => TestContext.Current.CancellationToken;

            public static WebApplication Create(ApplicationBuilderOptions? setup = null, string environment = "Testing")
            {
                var options = setup ?? new ApplicationBuilderOptions();
                var configured = options with
                {
                    Services = services =>
                    {
                        TestAuth.Configure(services);
                        options.Services?.Invoke(services);
                    },
                    Middleware = app =>
                    {
                        TestAuth.Use(app);
                        options.Middleware?.Invoke(app);
                    },
                };
                var root = ProjectRoot.Find(AppContext.BaseDirectory);
                var app = Application.Configure().CreateWeb(
                    ["--environment", environment, "--Logging:Console:LogLevel:Default=None"],
                    configured,
                    root);
                app.Urls.Add("http://127.0.0.1:0");
                return app;
            }

            public static async Task<HttpClient> StartClientAsync(this WebApplication app)
            {
                ArgumentNullException.ThrowIfNull(app);
                await app.StartAsync(Cancellation).ConfigureAwait(false);
                return new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
            }

            public static Task<HttpResponseMessage> GetPathAsync(this HttpClient client, string path)
            {
                ArgumentNullException.ThrowIfNull(client);
                return client.GetAsync(new Uri(path, UriKind.Relative), Cancellation);
            }
        }
        """;

    public static string StarterTests(string name) =>
        $$"""
        using {{name}}.App.Bootstrap;
        using {{name}}.Tests.Support.Http;
        using Larasharp.Framework.Console;
        using Larasharp.Framework.Testing;
        using Xunit;

        namespace {{name}}.Tests.Feature;

        public sealed class StarterTests
        {
            [Fact]
            public async Task UnknownRouteReturnsStructuredNotFound()
            {
                await using var app = TestApi.Create();
                var client = await app.StartTestClientAsync(TestApi.Cancellation);
                (await client.GetJsonAsync("/missing", TestApi.Cancellation))
                    .AssertNotFound()
                    .AssertJsonPath("code", "not_found");
            }

            [Fact]
            public async Task ConsoleKernelListsBuiltInCommands()
            {
                var kernel = Application.Configure().CreateConsole(AppContext.BaseDirectory);
                using var output = new StringWriter();
                using var error = new StringWriter();
                Assert.Equal(0, await kernel.RunAsync(["list"], output, error));
                Assert.Contains("serve", output.ToString(), StringComparison.Ordinal);
                Assert.Empty(error.ToString());
            }

            [Fact]
            public async Task AboutCommandReportsApplicationName()
            {
                var root = ProjectRoot.Find(AppContext.BaseDirectory);
                var kernel = Application.Configure().CreateConsole(root);
                using var output = new StringWriter();
                using var error = new StringWriter();
                Assert.Equal(0, await kernel.RunAsync(["about"], output, error));
                Assert.Contains("{{name}}", output.ToString(), StringComparison.Ordinal);
                Assert.Empty(error.ToString());
            }
        }
        """;

    public static string ExampleUnitTests(string name) =>
        $$"""
        using Xunit;

        namespace {{name}}.Tests.Unit;

        public sealed class ExampleUnitTests
        {
            [Fact]
            public void ExampleTestPasses() => Assert.True(true);
        }
        """;

    public static string NuGetConfig(string source) =>
        $"""
        <?xml version="1.0" encoding="utf-8"?>
        <configuration>
          <packageSources>
            <add key="larasharp-local" value="{System.Security.SecurityElement.Escape(source)}" />
            <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
          </packageSources>
        </configuration>
        """;

    public static string GitIgnore(bool ignoreNuGetConfig = false) =>
        ignoreNuGetConfig
            ? GitIgnoreBase + "\nNuGet.Config"
            : GitIgnoreBase;

    private const string GitIgnoreBase =
        """
        bin/
        obj/
        .env
        .larasharp/
        database/*.sqlite
        database/*.sqlite-wal
        database/*.sqlite-shm
        database/*.sqlite-journal
        database/*.migrate.lock
        database/tenants/
        storage/app/*
        !storage/app/.gitignore
        storage/framework/*
        !storage/framework/.gitignore
        storage/logs/*
        !storage/logs/.gitignore
        .vs/
        *.user
        """;

    public static string SqliteStarterMigration() =>
        """
        -- +migrate Up
        CREATE TABLE IF NOT EXISTS security_audit (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            actor TEXT NOT NULL,
            request_id TEXT NOT NULL,
            occurred_at TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%f0000Z', 'now')),
            event TEXT NOT NULL,
            succeeded INTEGER NOT NULL CHECK (succeeded IN (0, 1))
        );

        -- +migrate Down
        DROP TABLE IF EXISTS security_audit;
        """;

    public static string StorageGitIgnore() =>
        """
        *
        !.gitignore
        """;

    public static string Readme(string name) =>
        $"""
        # {name}

        Built with [Larasharp](https://github.com/avidianity/larasharp).

        ## Commands

        ```bash
        dotnet run --project app -- list
        dotnet run --project app -- serve
        dotnet run --project app -- make:controller Billing ReadInvoice
        dotnet run --project tests
        dotnet run --project tests -- --affected
        dotnet test -- --affected
        ```
        """;
}
