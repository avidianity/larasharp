using Larasharp.Framework.Authentication;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.OAuth;
using Larasharp.Framework.Tenancy;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace Larasharp.Tests.Unit.Configuration;

public sealed class PackageSettingsTests
{
    [Fact]
    public void OAuthRejectsAReplacedStore() => Check<OAuthOptions>(new OAuthServiceProvider());

    [Fact]
    public void TenancyRejectsAReplacedStore() => Check<TenancyOptions>(new TenancyServiceProvider());

    [Fact]
    public void JwtRejectsAReplacedStore() => Check<AuthOptions>(new JwtAuthenticationServiceProvider());

    private static void Check<T>(IServiceProviderModule package) where T : class
    {
        var services = new ServiceCollection();
        services.AddSingleton(new SettingsStore(new Dictionary<string, string>()));
        package.Register(services);
        services.AddSingleton(new JwtOptions());
        services.Replace(ServiceDescriptor.Singleton(new SettingsStore(new Dictionary<string, string>())));
        using var provider = services.BuildServiceProvider();
        var error = Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<T>());
        Assert.Contains("Register only one SettingsStore", error.Message, StringComparison.Ordinal);
    }
}
