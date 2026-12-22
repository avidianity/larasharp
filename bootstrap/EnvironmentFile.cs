using Larasharp.Framework.Configuration;
using System.Security.Cryptography;

namespace Larasharp.App.Bootstrap;

internal static class EnvironmentFile
{
    internal static ApplicationOptions Load(string root) =>
        Larasharp.App.Config.AppConfig.Load(root);

    internal static void Initialize(string root)
    {
        var template = File.ReadAllText(Path.Combine(root, ".env.example"));
        var content = template
            .Replace("# APP_KEY=", "APP_KEY=base64:" + Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)), StringComparison.Ordinal)
            .Replace("FILESYSTEM_KEY=change-me",
                "FILESYSTEM_KEY=" + Convert.ToHexString(RandomNumberGenerator.GetBytes(32)), StringComparison.Ordinal);
        FileProtection.WriteOwnerOnly(Path.Combine(root, ".env"), content, overwrite: false);
    }
}
