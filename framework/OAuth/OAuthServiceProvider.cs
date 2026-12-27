using Larasharp.Framework.Authentication.Contracts;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Contracts;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Http;
using Larasharp.Framework.Http.Contracts;
using Larasharp.Framework.OAuth.Clients;
using Larasharp.Framework.OAuth.Commands;
using Larasharp.Framework.OAuth.Consent;
using Larasharp.Framework.OAuth.Contracts;
using Larasharp.Framework.OAuth.Drivers;
using Larasharp.Framework.OAuth.Tokens;
using Microsoft.Extensions.DependencyInjection.Extensions;

[assembly: PackageProvider<Larasharp.Framework.OAuth.OAuthServiceProvider>]

namespace Larasharp.Framework.OAuth;

/// <summary>Registers the authorization server, the <c>oauth</c> guard, and the <c>oauth:*</c> commands.</summary>
/// <param name="configure">Changes the settings in code, after they are read from the environment.</param>
public sealed class OAuthServiceProvider(Action<OAuthOptions>? configure) : IServiceProviderModule, ICommandProvider
{
    /// <summary>Commands that create the first key can check supplied values before all required settings exist.</summary>
    internal sealed record Configured(OAuthOptions Options);

    /// <inheritdoc />
    public IReadOnlyList<CommandEntry> Commands { get; } =
    [
        typeof(OAuthInstallCommand),
        typeof(OAuthKeysCommand),
        typeof(OAuthClientCommand),
        typeof(OAuthClientsCommand),
        typeof(OAuthRevokeCommand),
        typeof(OAuthPurgeCommand),
    ];

    /// <summary>Uses the settings from the environment.</summary>
    public OAuthServiceProvider()
        : this(configure: null)
    {
    }

    /// <inheritdoc />
    public void Register(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(TimeProvider.System);
        services.AddSettings<OAuthOptions>();
        services.AddSingleton(provider =>
        {
            var settings = provider.GetService<SettingsStore>()?.Get<OAuthOptions>() ?? new OAuthOptions();
            var options = settings.ForApplication(provider.GetService<AppOptions>());
            configure?.Invoke(options);
            return new Configured(options);
        });
        services.Replace(ServiceDescriptor.Singleton<OAuthOptions>(static provider =>
            provider.GetRequiredService<Configured>().Options.Validated()));
        services.AddSingleton(provider => SigningKeys.Load(provider.GetRequiredService<OAuthOptions>()));
        services.AddSingleton<OAuthAddresses>();
        services.AddSingleton<AccessTokenIssuer>();
        services.AddTransient<IScopeTokenReader, AccessTokenScopeReader>();
        services.AddSingleton(provider => ClientMetadataFetcher.Create(provider.GetRequiredService<TimeProvider>()));
        services.AddSingleton<IPreflightCheck, OAuthPreflightCheck>();
        services.AddOptions<HttpOptions>().Configure<OAuthOptions>(OAuthLimiters.Configure);

        // With tenants, every tenant database has the tables.
        foreach (var files in OAuthSql.Files)
        {
            services.AddSingleton(provider => provider.GetService<IScopedApplication>() is { } application
                ? files with { MigrationFolder = application.MigrationFolder, NextStep = application.MigrationNextStep }
                : files);
        }

        services.AddScoped<OAuthSql>();
        services.AddScoped<GrantStore>();
        services.AddScoped<TokenGrants>();
        services.AddScoped<TokenInspector>();
        services.AddScoped<ClientStore>();
        services.AddScoped<IOAuthClients>(provider => provider.GetRequiredService<ClientStore>());
        services.AddScoped<ClientResolver>();
        services.AddScoped<ClientAuthenticator>();
        services.AddScoped<ClientRegistration>();
        services.AddScoped<ConsentStore>();
        services.AddScoped<IOAuthConsents>(provider => provider.GetRequiredService<ConsentStore>());
        services.AddScoped<PendingRequestStore>();
        services.AddScoped<AuthorizationRequests>();
        services.AddScoped<Approvals>();
        services.AddScoped<ApprovingUser>();
        services.AddScoped<BrowserBinding>();
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IAuthGuard, OAuthGuard>());

        services.AddScoped<OAuthInstallCommand>();
        services.AddScoped<OAuthKeysCommand>();
        services.AddScoped<OAuthClientCommand>();
        services.AddScoped<OAuthClientsCommand>();
        services.AddScoped<OAuthRevokeCommand>();
        services.AddScoped<OAuthPurgeCommand>();
    }
}
