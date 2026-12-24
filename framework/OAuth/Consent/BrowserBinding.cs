using Larasharp.Framework.Encryption;
using Larasharp.Framework.Encryption.Contracts;
using Larasharp.Framework.Http;
using Larasharp.Framework.Http.Contracts;
using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;

namespace Larasharp.Framework.OAuth.Consent;

/// <summary>Ties pending requests to one browser through an encrypted host-only cookie.</summary>
internal sealed class BrowserBinding(IEncrypter encrypter, OAuthOptions options)
{
    internal const string CookieName = "__Host-larasharp_oauth";
    private const string Purpose = "oauth-browser:";

    /// <summary>Returns the browser secret and keeps an existing one, so requests in several tabs stay valid.</summary>
    internal string Ensure(HttpContext context)
    {
        var browser = Read(context) ?? OpaqueToken.Create();
        context.AppendCookie(new HttpCookie(
            CookieName, encrypter.EncryptString(Purpose + browser), maxAge: options.RequestLifetime, sameSite: SameSiteMode.Lax));
        return browser;
    }

    internal string? Read(HttpContext context)
    {
        if (context.Cookie(CookieName) is not { Length: > 0 } cookie)
            return null;
        try
        {
            var value = encrypter.DecryptString(cookie);
            return value.StartsWith(Purpose, StringComparison.Ordinal) ? value[Purpose.Length..] : null;
        }
        catch (DecryptException)
        {
            return null;
        }
    }

    /// <summary>Derives the token that a decision must carry. Another site cannot compute it because it never sees the cookie.</summary>
    internal static string ApprovalToken(string browser, string requestId, string userId) =>
        Base64Url.EncodeToString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(browser), Encoding.UTF8.GetBytes($"{requestId}\n{userId}")));

    internal static bool IsApprovalToken(string? candidate, string browser, string requestId, string userId) =>
        candidate is not null && CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(candidate), Encoding.UTF8.GetBytes(ApprovalToken(browser, requestId, userId)));
}
