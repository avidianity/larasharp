using System.Security.Cryptography;
using Larasharp.Framework.Authentication;
using Larasharp.Framework.Authentication.Contracts;
using Larasharp.Framework.Authentication.Drivers;
using Larasharp.Framework.Configuration;
using Larasharp.Tests.Support.Core;
using Xunit;

namespace Larasharp.Tests.Unit.Authentication.Jwt;

public sealed class JwtOptionsLoaderTests
{
    private static readonly string ValidSecret = new('a', 32);
    private static readonly string PreviousSecret = new('b', 32);

    [Fact]
    public async Task LoadsJwtSettingsMasksSecretsAndResolvesAuthGuardFromEnv()
    {
        using var fixture = new Fixture();
        var token = TestContext.Current.CancellationToken;
        var baseEnv = await File.ReadAllTextAsync(fixture.PathName, token);

        var defaultOptions = ApplicationOptions.Load(fixture.PathName);
        Assert.Equal("null", Guard(defaultOptions));
        var defaultJwt = defaultOptions.Settings.Get<JwtOptions>();
        Assert.Null(defaultJwt.SigningKey);
        Assert.Equal(JwtAlgorithm.HS256, defaultJwt.Algorithm);

        var envWithJwt = baseEnv + $"""

            JWT_ALGORITHM=HS256
            JWT_SECRET={ValidSecret}
            JWT_PREVIOUS_SECRETS={PreviousSecret}
            JWT_KEY_ID=key-1
            JWT_ISSUER=larasharp
            JWT_AUDIENCE=mobile
            JWT_TTL_MINUTES=30
            JWT_REFRESH_TTL_MINUTES=1440
            JWT_LEEWAY_SECONDS=15
            JWT_COOKIE_NAME=auth_jwt
            """;
        await File.WriteAllTextAsync(fixture.PathName, envWithJwt, token);

        var appOptions = ApplicationOptions.Load(fixture.PathName);
        Assert.Equal("jwt", Guard(appOptions));

        var config = new ConfigRepository(appOptions);
        var masked = config.Masked();
        Assert.Equal("***", masked["JWT_SECRET"]);
        Assert.Equal("***", masked["JWT_PREVIOUS_SECRETS"]);
        Assert.False(config.Has("auth.defaults.guard"));

        var loadedFromApp = appOptions.Settings.Get<JwtOptions>();
        Assert.Equal(JwtAlgorithm.HS256, loadedFromApp.Algorithm);
        Assert.NotNull(loadedFromApp.SigningKey);
        Assert.Equal("key-1", loadedFromApp.SigningKey.KeyId);
        Assert.Single(loadedFromApp.PreviousKeys);
        Assert.Equal("larasharp", loadedFromApp.Issuer);
        Assert.Equal("mobile", loadedFromApp.Audience);
        Assert.Equal(TimeSpan.FromMinutes(30), loadedFromApp.AccessTokenTtl);
        Assert.Equal(TimeSpan.FromMinutes(1440), loadedFromApp.RefreshTokenTtl);
        Assert.Equal(TimeSpan.FromSeconds(15), loadedFromApp.Leeway);
        Assert.Equal("auth_jwt", loadedFromApp.CookieName);

        var loadedFromRepo = Load(new() { ["JWT_SECRET"] = config.String("JWT_SECRET"), ["JWT_KEY_ID"] = config.String("JWT_KEY_ID") });
        Assert.Equal("key-1", loadedFromRepo.SigningKey?.KeyId);

        await File.WriteAllTextAsync(fixture.PathName, baseEnv + "\nAUTH_GUARD=api-key\n", token);
        Assert.Equal("api-key", Guard(ApplicationOptions.Load(fixture.PathName)));

        using var verifyOnlyRsa = RSA.Create(2048);
        var verifyOnlyPem = verifyOnlyRsa.ExportSubjectPublicKeyInfoPem().Replace("\n", "\\n", StringComparison.Ordinal);
        await File.WriteAllTextAsync(fixture.PathName, baseEnv + $"\nJWT_ALGORITHM=RS256\nJWT_PUBLIC_KEY=\"{verifyOnlyPem}\"\n", token);
        Assert.Equal("jwt", Guard(ApplicationOptions.Load(fixture.PathName)));

        await File.WriteAllTextAsync(fixture.PathName, baseEnv + "\nAUTH_GUARD=invalid guard!\n", token);
        using var provider = new ServiceCollection().BuildServiceProvider();
        Assert.Throws<InvalidDataException>(() => ApplicationOptions.Load(fixture.PathName).Settings.Get<AuthOptions>().Check(provider));
    }

    private static string Guard(ApplicationOptions options)
    {
        var services = new ServiceCollection();
        new ConfigurationServiceProvider(options).Register(services);
        new AuthenticationServiceProvider().Register(services);
        new JwtAuthenticationServiceProvider().Register(services);
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        return scope.ServiceProvider.GetRequiredService<IAuthManager>().DefaultGuard;
    }

    private static JwtOptions Load(Dictionary<string, string> values)
    {
        var options = new SettingsStore(values).Get<JwtOptions>();
        using var provider = new ServiceCollection().BuildServiceProvider();
        options.Check(provider);
        return options;
    }

    [Fact]
    public void LoadsAsymmetricKeysAndRejectsInvalidSettings()
    {
        using var rsa = RSA.Create(2048);
        var rsaPrivateEscaped = rsa.ExportPkcs8PrivateKeyPem().Replace("\n", "\\n", StringComparison.Ordinal);
        var rsaPublicEscaped = rsa.ExportSubjectPublicKeyInfoPem().Replace("\n", "\\n", StringComparison.Ordinal);

        var rsaLoaded = Load(new Dictionary<string, string>
        {
            ["JWT_ALGORITHM"] = "RS256",
            ["JWT_PRIVATE_KEY"] = rsaPrivateEscaped,
            ["JWT_PUBLIC_KEY"] = rsaPublicEscaped,
            ["JWT_KEY_ID"] = "rsa-1",
        });
        Assert.Equal(JwtKeyKind.Rsa, rsaLoaded.SigningKey!.Kind);
        Assert.True(rsaLoaded.SigningKey.CanSign);

        var rsaPublicOnly = Load(new Dictionary<string, string>
        {
            ["JWT_ALGORITHM"] = "RS256",
            ["JWT_PUBLIC_KEY"] = rsaPublicEscaped,
        });
        Assert.False(rsaPublicOnly.SigningKey!.CanSign);

        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var ecPrivate = ecdsa.ExportPkcs8PrivateKeyPem();
        var ecPublic = ecdsa.ExportSubjectPublicKeyInfoPem();

        var ecLoaded = Load(new Dictionary<string, string>
        {
            ["JWT_ALGORITHM"] = "ES256",
            ["JWT_PRIVATE_KEY"] = ecPrivate,
        });
        Assert.Equal(JwtKeyKind.Ecdsa, ecLoaded.SigningKey!.Kind);

        var ecPublicOnly = Load(new Dictionary<string, string>
        {
            ["JWT_ALGORITHM"] = "ES256",
            ["JWT_PUBLIC_KEY"] = ecPublic,
        });
        Assert.False(ecPublicOnly.SigningKey!.CanSign);

        Assert.Equal("***", new ConfigRepository([new("JWT_PRIVATE_KEY", ecPrivate)]).Masked()["JWT_PRIVATE_KEY"]);

        Dictionary<string, string>[] invalidConfigs =
        [
            new() { ["JWT_ALGORITHM"] = "none" },
            new() { ["JWT_ALGORITHM"] = "HS256", ["JWT_PUBLIC_KEY"] = rsaPublicEscaped },
            new() { ["JWT_LEEWAY_SECONDS"] = "-0" },
            new() { ["JWT_TTL_MINUTES"] = "+5" },
            new() { ["JWT_SECRET"] = "too-short" },
            new() { ["JWT_ALGORITHM"] = "HS512", ["JWT_SECRET"] = ValidSecret },
            new() { ["JWT_ALGORITHM"] = "HS256", ["JWT_PRIVATE_KEY"] = rsaPrivateEscaped },
            new() { ["JWT_ALGORITHM"] = "RS256", ["JWT_SECRET"] = ValidSecret },
            new() { ["JWT_ALGORITHM"] = "RS256", ["JWT_PREVIOUS_SECRETS"] = ValidSecret },
            new() { ["JWT_PREVIOUS_SECRETS"] = ValidSecret + "," },
            new() { ["JWT_ALGORITHM"] = "RS256", ["JWT_PRIVATE_KEY"] = "not-a-pem" },
            new() { ["JWT_ALGORITHM"] = "ES256", ["JWT_PUBLIC_KEY"] = "not-a-pem" },
            new() { ["JWT_ALGORITHM"] = "ES384", ["JWT_PRIVATE_KEY"] = ecPrivate },
            new() { ["JWT_ALGORITHM"] = "ES384", ["JWT_PUBLIC_KEY"] = ecPublic },
            new() { ["JWT_TTL_MINUTES"] = "0" },
            new() { ["JWT_REFRESH_TTL_MINUTES"] = "-5" },
            new() { ["JWT_LEEWAY_SECONDS"] = "-1" },
        ];
        foreach (var invalid in invalidConfigs)
            Assert.Throws<InvalidDataException>(() => Load(invalid));
    }

    [Fact]
    public async Task JwtServiceProviderWiresServicesCleanly()
    {
        var services = new ServiceCollection();
        services.AddSingleton(new SettingsStore(new Dictionary<string, string> { ["JWT_SECRET"] = ValidSecret }));
        new AuthenticationServiceProvider().Register(services);
        new JwtAuthenticationServiceProvider().Register(services);

        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        using var scope = provider.CreateScope();
        var auth = scope.ServiceProvider.GetRequiredService<IAuthManager>();
        Assert.Equal("jwt", auth.DefaultGuard);
        Assert.IsType<JwtAuthGuard>(auth.Guard("jwt"));
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<IJwtTokenService>());

        var emptyServices = new ServiceCollection();
        new AuthenticationServiceProvider().Register(emptyServices);
        new JwtAuthenticationServiceProvider().Register(emptyServices);
        await using var emptyProvider = emptyServices.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        Assert.Null(emptyProvider.GetRequiredService<JwtOptions>().SigningKey);

        using var fixture = new Fixture();
        var appServices = new ServiceCollection();
        appServices.AddSingleton(ApplicationOptions.Load(fixture.PathName));
        new AuthenticationServiceProvider().Register(appServices);
        new JwtAuthenticationServiceProvider().Register(appServices);
        await using var appProvider = appServices.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        Assert.Null(appProvider.GetRequiredService<JwtOptions>().SigningKey);
    }
}
