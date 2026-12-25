using Larasharp.Framework.Configuration;
using Larasharp.Framework.Console;
using System.Security.Cryptography;

namespace Larasharp.Framework.Bootstrap;

/// <summary>Loads and initializes project <c>.env</c> files with owner-only permissions.</summary>
public static class EnvironmentFile
{
    public static ApplicationOptions Load(
        string root,
        Action<ApplicationOptionsBuilder>? configure = null,
        bool allowSample = false) =>
        NameMissing(root, () => EnvironmentSelection.Load(root, allowSample), ", or set APP_NAME and the other settings in the process environment").Configure(configure);

    /// <summary>Names the file when <paramref name="read"/> misses it. Only the source tree of an application has the command <c>env:init</c>, which copies the sample to <c>.env</c>.</summary>
    internal static T NameMissing<T>(string root, Func<T> read, string alternative = "")
    {
        try
        {
            return read();
        }
        catch (FileNotFoundException cause)
        {
            var name = Path.GetFileName(cause.FileName);
            var create = name == ".env" && ProjectRoot.IsSource(root) && File.Exists(ApplicationOptions.SamplePath(root)) ? "Create it with 'env:init'" : "Create it";
            var error = new FileNotFoundException(
                $"The configuration file '{name}' is missing. {create}{alternative}.", cause.FileName, cause);
            error.Data["larasharp.config.safe"] = true;
            throw error;
        }
    }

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
