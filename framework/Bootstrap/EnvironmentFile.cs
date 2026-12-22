using Larasharp.Framework.Configuration;
using System.Security.Cryptography;

namespace Larasharp.Framework.Bootstrap;

/// <summary>Loads and initializes project <c>.env</c> files with owner-only permissions.</summary>
public static class EnvironmentFile
{
    public static ApplicationOptions Load(
        string root,
        Action<ApplicationOptionsBuilder>? configure = null,
        bool allowSample = false) =>
        EnvironmentSelection.Load(root, allowSample).Configure(configure);

    public static void Initialize(string root)
    {
        var template = File.ReadAllText(Path.Combine(root, ".env.example"));
        var content = template
            .Replace("# APP_KEY=", "APP_KEY=base64:" + Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)), StringComparison.Ordinal)
            .Replace("FILESYSTEM_KEY=change-me",
                "FILESYSTEM_KEY=" + Convert.ToHexString(RandomNumberGenerator.GetBytes(32)), StringComparison.Ordinal);
        FileProtection.WriteOwnerOnly(Path.Combine(root, ".env"), content, overwrite: false);
    }
}
