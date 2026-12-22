using System.Security.Cryptography;
using Larasharp.Framework.Authentication;
using Larasharp.Framework.Authentication.Contracts;
using Larasharp.Framework.Authentication.Drivers;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Configuration.Contracts;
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
        Assert.Equal("null", defaultOptions.Auth.Default);
        Assert.Equal("null", defaultOptions.Auth.Guard);
        var defaultJwt = JwtOptionsLoader.Load(defaultOptions);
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
        Assert.Equal("jwt", appOptions.Auth.Default);

        var config = new ConfigRepository(appOptions);
        var masked = config.Masked();
        Assert.Equal("***", masked["JWT_SECRET"]);
        Assert.Equal("***", masked["JWT_PREVIOUS_SECRETS"]);
        Assert.Equal("jwt", config.String("auth.guard"));

        var loadedFromApp = JwtOptionsLoader.Load(appOptions);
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

        var loadedFromRepo = JwtOptionsLoader.Load(config);
        Assert.Equal("key-1", loadedFromRepo.SigningKey?.KeyId);

        await File.WriteAllTextAsync(fixture.PathName, baseEnv + "\nAUTH_GUARD=api-key\n", token);
        Assert.Equal("api-key", ApplicationOptions.Load(fixture.PathName).Auth.Default);

        using var verifyOnlyRsa = RSA.Create(2048);
        var verifyOnlyPem = verifyOnlyRsa.ExportSubjectPublicKeyInfoPem().Replace("\n", "\\n", StringComparison.Ordinal);
        await File.WriteAllTextAsync(fixture.PathName, baseEnv + $"\nJWT_ALGORITHM=RS256\nJWT_PUBLIC_KEY=\"{verifyOnlyPem}\"\n", token);
        Assert.Equal("jwt", ApplicationOptions.Load(fixture.PathName).Auth.Default);

        await File.WriteAllTextAsync(fixture.PathName, baseEnv + "\nAUTH_GUARD=invalid guard!\n", token);
        Assert.Throws<InvalidDataException>(() => ApplicationOptions.Load(fixture.PathName));
    }

    [Fact]
    public void LoadsAsymmetricKeysAndRejectsInvalidSettings()
    {
        using var rsa = RSA.Create(2048);
        var rsaPrivateEscaped = rsa.ExportPkcs8PrivateKeyPem().Replace("\n", "\\n", StringComparison.Ordinal);
        var rsaPublicEscaped = rsa.ExportSubjectPublicKeyInfoPem().Replace("\n", "\\n", StringComparison.Ordinal);

        var rsaLoaded = JwtOptionsLoader.Load(new Dictionary<string, string>
        {
            ["JWT_ALGORITHM"] = "RS256",
            ["JWT_PRIVATE_KEY"] = rsaPrivateEscaped,
            ["JWT_PUBLIC_KEY"] = rsaPublicEscaped,
            ["JWT_KEY_ID"] = "rsa-1",
        });
        Assert.Equal(JwtKeyKind.Rsa, rsaLoaded.SigningKey!.Kind);
        Assert.True(rsaLoaded.SigningKey.CanSign);

        var rsaPublicOnly = JwtOptionsLoader.Load(new Dictionary<string, string>
        {
            ["JWT_ALGORITHM"] = "RS256",
            ["JWT_PUBLIC_KEY"] = rsaPublicEscaped,
        });
        Assert.False(rsaPublicOnly.SigningKey!.CanSign);

        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var ecPrivate = ecdsa.ExportPkcs8PrivateKeyPem();
        var ecPublic = ecdsa.ExportSubjectPublicKeyInfoPem();

        var ecLoaded = JwtOptionsLoader.Load(new Dictionary<string, string>
        {
            ["JWT_ALGORITHM"] = "ES256",
            ["JWT_PRIVATE_KEY"] = ecPrivate,
        });
        Assert.Equal(JwtKeyKind.Ecdsa, ecLoaded.SigningKey!.Kind);

        var ecPublicOnly = JwtOptionsLoader.Load(new Dictionary<string, string>
        {
            ["JWT_ALGORITHM"] = "ES256",
            ["JWT_PUBLIC_KEY"] = ecPublic,
        });
        Assert.False(ecPublicOnly.SigningKey!.CanSign);

        Assert.Equal("***", new ConfigRepository([new("JWT_PRIVATE_KEY", ecPrivate)]).Masked()["JWT_PRIVATE_KEY"]);

        Dictionary<string, string>[] invalidConfigs =
        [
            new() { ["JWT_ALGORITHM"] = "none" },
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
            Assert.Throws<InvalidDataException>(() => JwtOptionsLoader.Load(invalid));
    }

    [Fact]
    public async Task JwtServiceProviderWiresServicesCleanly()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IConfigRepository>(new ConfigRepository([new("JWT_SECRET", ValidSecret)]));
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
