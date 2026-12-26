using Larasharp.Framework.Bootstrap.Console;
using Larasharp.Framework.Bootstrap.Console.Commands;
using Larasharp.Framework.Broadcasting.Contracts;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Contracts;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Http;
using Larasharp.Framework.OpenApi;
using Larasharp.Framework.Scheduling;
using System.Reflection;

namespace Larasharp.Framework.Bootstrap;

/// <summary>Fluent application configuration for HTTP, console, providers, middleware, exceptions, and domain config.</summary>
public sealed class ApplicationDefinition
{
    private ApplicationDefinition(Assembly applicationAssembly) => ApplicationAssembly = applicationAssembly;

    public Assembly ApplicationAssembly { get; }
    public Func<IEnumerable<IServiceProviderModule>>? ProvidersFactory { get; private set; }
    public Func<IEnumerable<IServiceProviderModule>>? PackagesFactory { get; private set; }
    public Action<ApplicationOptionsBuilder>? ConfigureOptions { get; private set; }
    public Action<HttpOptions, ApplicationOptions>? ConfigureHttp { get; private set; }
    public OpenApiSettings OpenApi { get; private set; } = new("api", "current");
    public Action<WebApplication>? MapApiRoutes { get; private set; }
    public Action<Schedule>? RegisterConsoleRoutes { get; private set; }
    public Action<IBroadcastChannelRegistry>? RegisterBroadcastChannels { get; private set; }
    public Action<IApplicationBuilder>? ConfigureMiddleware { get; private set; }
    public Action<ExceptionConfiguration>? ConfigureExceptions { get; private set; }

    public static ApplicationDefinition Create(Assembly applicationAssembly)
    {
        ArgumentNullException.ThrowIfNull(applicationAssembly);
        return new(applicationAssembly);
    }

    public ApplicationDefinition WithProviders(Func<IEnumerable<IServiceProviderModule>> providers)
    {
        ArgumentNullException.ThrowIfNull(providers);
        ProvidersFactory = providers;
        return this;
    }

    /// <summary>Registers the providers of the installed packages, for example with the generated method <c>Packages.All</c>.</summary>
    public ApplicationDefinition WithPackages(Func<IEnumerable<IServiceProviderModule>> packages)
    {
        ArgumentNullException.ThrowIfNull(packages);
        PackagesFactory = packages;
        return this;
    }

    public ApplicationDefinition WithConfig(Action<ApplicationOptionsBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        ConfigureOptions += configure;
        return this;
    }

    public ApplicationDefinition WithConfig(Action<ApplicationOptionsBuilder, Env> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        ConfigureOptions += builder => configure(builder, builder.Vars);
        return this;
    }

    public ApplicationDefinition WithHttp(Action<HttpOptions, ApplicationOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        ConfigureHttp += configure;
        return this;
    }

    public ApplicationDefinition WithOpenApi(OpenApiSettings document)
    {
        ArgumentNullException.ThrowIfNull(document);
        OpenApi = document;
        return this;
    }

    public ApplicationDefinition WithRouting(
        Action<WebApplication>? api = null,
        Action<Schedule>? console = null,
        Action<IBroadcastChannelRegistry>? channels = null)
    {
        if (api is not null)
            MapApiRoutes = api;
        if (console is not null)
            RegisterConsoleRoutes = console;
        if (channels is not null)
            RegisterBroadcastChannels = channels;
        return this;
    }

    public ApplicationDefinition WithMiddleware(Action<IApplicationBuilder> middleware)
    {
        ArgumentNullException.ThrowIfNull(middleware);
        ConfigureMiddleware += middleware;
        return this;
    }

    public ApplicationDefinition WithExceptions(Action<ExceptionConfiguration> exceptions)
    {
        ArgumentNullException.ThrowIfNull(exceptions);
        ConfigureExceptions += exceptions;
        return this;
    }

    /// <summary>
    /// Creates the providers of the installed packages, and then the providers of the application.
    /// A provider of the application takes the place of the package provider with the same type.
    /// </summary>
    internal IServiceProviderModule[] CreateProviders()
    {
        IServiceProviderModule[] application = [.. ProvidersFactory?.Invoke() ?? []];
        IServiceProviderModule[] packages =
        [
            .. (PackagesFactory?.Invoke() ?? []).Select(package =>
                application.FirstOrDefault(provider => provider.GetType() == package.GetType()) ?? package),
        ];
        return [.. packages, .. application.Where(provider => !packages.Contains(provider))];
    }

    /// <summary>Finds the commands that the packages and the application contribute.</summary>
    internal ConsoleServiceProvider CreateCommands() => new(
        ApplicationAssembly,
        CreateProviders().OfType<ICommandProvider>().SelectMany(static provider => provider.Commands),
        RuntimeCommands.Types);

    public ApplicationOptions LoadConfiguration(string root, bool allowSample = false) =>
        EnvironmentFile.Load(root, ConfigureOptions, allowSample);

    public WebApplication CreateContract() => ApplicationHost.CreateContract(this);

    public WebApplication CreateWeb(string[] args, ApplicationBuilderOptions? setup = null, string? root = null) =>
        ApplicationHost.Create(this, args, setup, root);

    public Task RunConsoleHostAsync(
        string root,
        Func<IServiceProvider, CancellationToken, Task> action,
        CancellationToken cancellationToken = default) =>
        ConsoleHost.RunAsync(this, root, action, cancellationToken);

    public Task<int> RunConsoleHostAsync(
        string root,
        Func<IServiceProvider, CancellationToken, Task<int>> action,
        CancellationToken cancellationToken = default) =>
        ConsoleHost.RunAsync(this, root, action, cancellationToken);

    public ConsoleKernel CreateConsole(string root, bool source = true) => new(this, root, source);

    public Task<int> RunConsoleAsync(
        string[] args,
        string? workingDirectory = null,
        TextWriter? output = null,
        TextWriter? error = null,
        TextReader? input = null,
        CancellationToken cancellationToken = default) =>
        ConsoleKernel.ExecuteEntryPointAsync(this, args, workingDirectory, output, error, input, cancellationToken);
}
