using Larasharp.Framework.Support;
using Larasharp.Framework.Tenancy.Exceptions;
using System.Security.Cryptography;
using System.Text;

namespace Larasharp.Framework.Tenancy.Cells;

/// <summary>
/// Makes the value that PostgreSQL stores for a password with SCRAM-SHA-256.
/// The server takes it instead of the password, so the password never leaves this process.
/// </summary>
internal static class ScramVerifier
{
    private const int Iterations = 4096;
    private const int SaltSize = 16;

    /// <exception cref="TenancyException">Clients could change the password before they use it, so it would not match.</exception>
    internal static string Create(Secret password) => Create(password, RandomNumberGenerator.GetBytes(SaltSize));

    internal static string Create(Secret password, byte[] salt)
    {
        var text = password.Reveal();
        if (text.AsSpan().ContainsAnyExceptInRange(' ', '~'))
            throw new TenancyException("The password of a database login may have only the letters, digits and signs of ASCII.");
        var salted = Rfc2898DeriveBytes.Pbkdf2(Encoding.ASCII.GetBytes(text), salt, Iterations, HashAlgorithmName.SHA256, SHA256.HashSizeInBytes);
        var storedKey = SHA256.HashData(HMACSHA256.HashData(salted, "Client Key"u8));
        var serverKey = HMACSHA256.HashData(salted, "Server Key"u8);
        return $"SCRAM-SHA-256${Iterations}:{Convert.ToBase64String(salt)}${Convert.ToBase64String(storedKey)}:{Convert.ToBase64String(serverKey)}";
    }
}
