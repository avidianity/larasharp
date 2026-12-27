using Larasharp.Framework.Configuration;
using Larasharp.Framework.Configuration.Contracts;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Support;
using Larasharp.Framework.Tenancy.Exceptions;

namespace Larasharp.Framework.Tenancy.Cells;

/// <summary>The keys a cell must compare even if its application does not install the OAuth server.</summary>
internal sealed record CellSettings(
    Secret? Active, Secret? Next, IReadOnlyList<Secret> Previous) : ISettings<CellSettings>
{
    public static string Section => "cells";

    public static CellSettings Read(Env env) => new(
        env.OptionalSecret("OAUTH_PRIVATE_KEY"),
        env.OptionalSecret("OAUTH_NEXT_KEY"),
        env.SecretList("OAUTH_PREVIOUS_KEYS"));

    public void Check(IServiceProvider services)
    {
        if (services.GetService<AppOptions>() is not { Instance.Length: > 0 } || services.GetService<RunningCommand>()?.Name == "oauth:keys")
            return;
        try
        {
            _ = KeyFingerprints.OAuthKeys(services.GetService<CellSettings>() ?? this);
        }
        catch (TenancyException error)
        {
            throw SettingsError.From(error);
        }
    }
}
