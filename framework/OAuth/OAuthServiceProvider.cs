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
public sealed class OAuthServiceProvider : IServiceProviderModule, ICommandProvider
{
    /// <inheritdoc />
    public void Register(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(TimeProvider.System);
        services.AddSettings<OAuthOptions>();
        services.TryAddSingleton(provider => new OAuthOptions().ForApplication(provider.GetService<AppOptions>()));
        services.AddSingleton(provider => SigningKeys.Load(provider.GetRequiredService<OAuthOptions>().Validated()));
        services.AddSingleton<OAuthAddresses>();
        services.AddSingleton<AccessTokenIssuer>();
        services.AddTransient<IScopeTokenReader, AccessTokenScopeReader>();
        services.AddSingleton(provider => ClientMetadataFetcher.Create(provider.GetRequiredService<TimeProvider>()));
        services.AddSingleton<IPreflightCheck, OAuthPreflightCheck>();
        services.AddOptions<HttpOptions>().Configure<OAuthOptions>(static (http, options) => OAuthLimiters.Configure(http, options.Validated()));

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
        services.AddDriverName<IAuthGuard>(OAuthGuard.GuardName);
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IAuthGuard, OAuthGuard>());

        services.AddScoped<OAuthInstallCommand>();
        services.AddScoped<OAuthKeysCommand>();
        services.AddScoped<OAuthClientCommand>();
        services.AddScoped<OAuthClientsCommand>();
        services.AddScoped<OAuthRevokeCommand>();
        services.AddScoped<OAuthPurgeCommand>();
    }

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
}
