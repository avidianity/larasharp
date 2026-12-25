using Larasharp.Framework.Console;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Tenancy.Databases;
using Larasharp.Framework.Tenancy.Exceptions;
using System.Globalization;

namespace Larasharp.Framework.Tenancy.Commands;

[CommandSignature("tenant:key {code} {--create=} {--replace=} {--keep-days=} {--remove=}", "Show, create, replace, or remove the public keys of a tenant.")]
internal sealed class TenantKeyCommand(IDatabaseManager manager, TenantStore store, TenantKeys keys, TenancyOptions options) : TenantCommand(manager)
{
    private const int DefaultKeepDays = 7;
    private const int MaxKeepDays = 3650;
    private static readonly string[] Actions = ["create", "replace", "remove"];

    protected override async Task<int> RunAsync(ConsoleContext context)
    {
        var tenant = await FindAsync(store, context).ConfigureAwait(false);
        var token = context.CancellationToken;
        if (Actions.Count(name => context.Option(name) is not null) > 1)
            throw new TenancyException("Use only one of --create, --replace and --remove.");
        if (context.Option("keep-days") is not null && context.Option("replace") is null)
            throw new TenancyException("--keep-days works only with --replace.");
        var keep = ReadKeepDays(context.Option("keep-days"));
        if (context.Option("create") is { } created)
            await keys.CreateAsync(tenant, TenantKey.ParsePurpose(created), token).ConfigureAwait(false);
        if (context.Option("replace") is { } replaced)
            await keys.ReplaceAsync(tenant, TenantKey.ParsePurpose(replaced), keep, token).ConfigureAwait(false);
        if (context.Option("remove") is { } removed)
            await keys.RemoveAsync(tenant, removed, token).ConfigureAwait(false);

        Show(context, tenant, await keys.ListAsync(tenant, token).ConfigureAwait(false));
        return CommandExitCodes.Success;
    }

    private void Show(ConsoleContext context, Tenant tenant, IReadOnlyList<TenantKey> current)
    {
        if (current.Count == 0)
        {
            context.Output.Line($"Tenant '{tenant.Code}' has no keys.");
            return;
        }

        context.Output.Table(
            ["Purpose", "Key", "Works until"],
            current.Select(static key => new[]
            {
                TenantKey.PurposeToString(key.Purpose),
                key.Value,
                key.ExpiresAt?.UtcDateTime.ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture) ?? "no limit",
            }));
        if (options.NormalizedSharedHosts.Count == 0)
            context.Output.Line("TENANCY_SHARED_HOSTS is empty, so no request uses these keys yet.");
    }

    private static TimeSpan ReadKeepDays(string? value)
    {
        if (value is null)
            return TimeSpan.FromDays(DefaultKeepDays);
        return int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var days) && days <= MaxKeepDays
            ? TimeSpan.FromDays(days)
            : throw new TenancyException($"--keep-days must be a whole number from 0 to {MaxKeepDays}.");
    }
}
