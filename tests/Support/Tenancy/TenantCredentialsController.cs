using Larasharp.Framework.Authentication;
using Larasharp.Framework.Authentication.Contracts;
using Larasharp.Framework.Authentication.Drivers;
using Larasharp.Framework.Encryption;
using Larasharp.Framework.Encryption.Contracts;
using Larasharp.Framework.Http.Contracts;
using Microsoft.AspNetCore.Mvc;
using System.Security.Cryptography;

namespace Larasharp.Tests.Support.Tenancy;

/// <summary>Issues and checks every kind of credential.</summary>
[Route("/credentials")]
internal class TenantCredentialsController(IServiceProvider services) : Larasharp.Framework.Http.Controllers.Controller
{
    internal const string ValueHeader = "X-Credential";

    /// <summary>The credentials that both a tenant and a central host can issue.</summary>
    internal static readonly string[] Kinds = ["access", "refresh", "encrypted", "encrypted-bytes", "signed-url"];

    private readonly IEncrypter encrypter = services.GetRequiredService<IEncrypter>();
    private readonly ISignedUrlGenerator urls = services.GetRequiredService<ISignedUrlGenerator>();

    private JwtAuthGuard Tokens => (JwtAuthGuard)services.GetRequiredService<IAuthManager>().Guard(JwtAuthGuard.GuardName);

    private string Value => Request.Headers[ValueHeader].ToString();

    /// <summary>Gives the path of the endpoints for a host.</summary>
    internal static string PathFor(string host) => host == "admin.example.com" ? "/central-credentials/" : "/credentials/";

    [HttpGet("user")]
    public async Task<string> Who(CancellationToken cancellationToken) =>
        (await Tokens.AuthenticateAsync(AuthRequest.FromHttpContext(HttpContext), cancellationToken).ConfigureAwait(false))
            .Principal?.FindFirst("sub")?.Value ?? "none";

    [HttpGet("{kind}")]
    public async Task<string> Issue(string kind, CancellationToken cancellationToken) => kind switch
    {
        "access" => (await Tokens.IssueAsync(new AuthUser("7"), null, cancellationToken).ConfigureAwait(false)).AccessToken,
        "refresh" => (await Tokens.IssueAsync(new AuthUser("7"), null, cancellationToken).ConfigureAwait(false)).RefreshToken!,
        "encrypted" => encrypter.Encrypt("secret"),
        "encrypted-bytes" => Convert.ToBase64String(encrypter.EncryptBytes("secret"u8)),
        _ => urls.TemporarySign("https://same.example.com/orders/1", TimeSpan.FromMinutes(5)),
    };

    [HttpGet("{kind}/check")]
    public async Task<bool> Check(string kind, CancellationToken cancellationToken)
    {
        try
        {
            return kind switch
            {
                "access" => (await Tokens.AuthenticateAsync(Bearer(Value), cancellationToken).ConfigureAwait(false)).IsAuthenticated,
                "refresh" => await Tokens.RefreshAsync(Value, cancellationToken).ConfigureAwait(false) is not null,
                "encrypted" => encrypter.Decrypt<string>(Value) == "secret",
                "encrypted-bytes" => encrypter.DecryptBytes(Convert.FromBase64String(Value)).AsSpan().SequenceEqual("secret"u8),
                _ => urls.HasValidSignature(Value),
            };
        }
        catch (Exception error) when (error is DecryptException or CryptographicException)
        {
            return false;
        }
    }

    [HttpGet("revoke/token")]
    public async Task<string> Revoke(CancellationToken cancellationToken)
    {
        await Tokens.RevokeAsync(Value, cancellationToken).ConfigureAwait(false);
        return "done";
    }

    private static AuthRequest Bearer(string token) =>
        new(new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Authorization"] = "Bearer " + token });
}
