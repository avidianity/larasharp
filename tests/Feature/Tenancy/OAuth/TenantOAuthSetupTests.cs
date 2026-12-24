using Larasharp.Tests.Support.Tenancy;
using Xunit;

namespace Larasharp.Tests.Feature.Tenancy.OAuth;

/// <summary>Checks the commands of the OAuth package in an application with tenants, and the errors of a wrong setup.</summary>
public sealed class TenantOAuthSetupTests
{
    [Fact]
    public async Task InstallWritesTheTenantMigrationAndStoreCommandsNeedATenant()
    {
        var workspace = await TenancyWorkspace.CreateAsync(null, TenantOAuthApp.Environment, TenantOAuthApp.Modules());
        await using var workspaceLifetime = workspace.ConfigureAwait(true);

        var output = await workspace.RunAsync("oauth:install");
        Assert.Contains("Created database/tenant/migrations/sqlite/", output, StringComparison.Ordinal);
        Assert.Contains("run 'tenant:migrate'", output, StringComparison.Ordinal);
        await workspace.CreateTenantsAsync("aa");

        foreach (var command in (string[][])[["oauth:clients"], ["oauth:client", "Portal", "--public", "--redirect=https://a.example/cb"], ["oauth:revoke", "x"], ["oauth:purge"]])
        {
            var (exitCode, error) = await workspace.TryRunAsync(command);
            Assert.Equal(1, exitCode);
            Assert.Contains($"tenant:run <code> -- {command[0]}", error, StringComparison.Ordinal);
        }

        await workspace.RunAsync("tenant:run", "aa", "--", "oauth:client", "Portal", "--public", "--redirect=https://a.example/cb");
        Assert.Contains("Portal", await workspace.RunAsync("tenant:run", "aa", "--", "oauth:clients"), StringComparison.Ordinal);
        await workspace.RunAsync("tenant:run", "aa", "--", "oauth:purge");
    }

    [Fact]
    public async Task ServerExplainsTablesInTheCentralDatabase()
    {
        var workspace = await TenancyWorkspace.CreateAsync(null, TenantOAuthApp.Environment, TenantOAuthApp.Modules());
        await using var workspaceLifetime = workspace.ConfigureAwait(true);
        var folder = Directory.CreateDirectory(workspace.PathOf("database", "migrations", "sqlite"));
        await File.WriteAllTextAsync(Path.Combine(folder.FullName, "20260101000000_create_oauth_tables.sql"), "select 1;", TenancyWorkspace.Token);

        var error = await Assert.ThrowsAnyAsync<Exception>(async () =>
            await (await TenancyWebApp.StartAsync(workspace).ConfigureAwait(false)).DisposeAsync().ConfigureAwait(false));

        Assert.Contains("Run 'oauth:install', and then 'tenant:migrate'", error.ToString(), StringComparison.Ordinal);
    }
}
