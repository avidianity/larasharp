using Larasharp.Framework.Tenancy.Contracts;
using Larasharp.Tests.Support.Tenancy;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy;

/// <summary>Runs tenant commands for tenants that this installation serves, holds, or does not serve.</summary>
[Trait("Category", "Integration")]
public sealed class TenantGateCommandTests
{
    private const string Held = "Tenant 'bb' takes no work at the moment. Try again soon.";
    private const string Elsewhere = "Another installation works for tenant 'cc'.";
    private readonly TenantGateModule gate = new();

    [Fact]
    public Task CommandsSeeOnlyTheTenantsOfTheirInstallation() => RunAsync(async app =>
    {
        var list = await app.RunAsync("tenant:list").ConfigureAwait(true);
        Assert.Contains("aa.example.com", list, StringComparison.Ordinal);
        Assert.Contains("bb.example.com", list, StringComparison.Ordinal);
        Assert.DoesNotContain("cc.example.com", list, StringComparison.Ordinal);

        var (exitCode, output) = await app.TryRunAsync("tenant:migrate").ConfigureAwait(true);
        Assert.NotEqual(0, exitCode);
        Assert.Contains("Tenant 'bb' failed: " + Held, output, StringComparison.Ordinal);
        Assert.Contains("Done: aa", output, StringComparison.Ordinal);
        Assert.DoesNotContain("cc", output, StringComparison.Ordinal);
    });

    [Theory]
    [InlineData("bb", Held)]
    [InlineData("cc", Elsewhere)]
    public Task CommandsRefuseWork(string code, string message) => RunAsync(async app =>
    {
        foreach (var arguments in new string[][] { ["tenant:migrate", "--tenant=" + code], ["tenant:run", code, "about"] })
        {
            var (exitCode, output) = await app.TryRunAsync(arguments).ConfigureAwait(true);
            Assert.NotEqual(0, exitCode);
            Assert.Contains(message, output, StringComparison.Ordinal);
        }

        Assert.Contains("is paused", await app.RunAsync("tenant:pause", code).ConfigureAwait(true), StringComparison.Ordinal);
    });

    /// <summary>A tenant that no installation serves would exist without a way to create its database.</summary>
    [Fact]
    public Task TenantIsAssignedBeforeItIsCreated() => RunAsync(async app =>
    {
        var (exitCode, output) = await app.TryRunAsync("tenant:create", "dd", "--hostname=dd.example.com").ConfigureAwait(true);

        Assert.NotEqual(0, exitCode);
        Assert.Contains(
            "Tenant 'dd' is not assigned to this installation. Create it with the tool that assigns tenants to installations, and then run this command again.",
            output,
            StringComparison.Ordinal);
        await app.UseAsync(async services => Assert.Null(
            await services.GetRequiredService<ITenantStore>().FindByCodeAsync("dd", TenancyWorkspace.Token).ConfigureAwait(false))).ConfigureAwait(true);
    });

    private Task RunAsync(Func<TenancyWorkspace, Task> test) => TenancyDrivers.RunAsync(
        "sqlite",
        async app =>
        {
            await app.CreateTenantsAsync("aa", "bb", "cc").ConfigureAwait(false);
            await app.UseAsync(async services =>
            {
                await gate.OpenAsync(services, "aa").ConfigureAwait(false);
                await gate.HoldAsync(services, "bb").ConfigureAwait(false);
            }).ConfigureAwait(false);
            await test(app).ConfigureAwait(false);
        },
        modules: gate);
}
