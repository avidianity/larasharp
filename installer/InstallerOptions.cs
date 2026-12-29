using System.Globalization;
using System.Reflection;
using System.Text;

namespace Larasharp.Installer;

internal sealed record InstallerOptions
{
    public static readonly string[] Databases = ["postgres", "sqlite", "none"];
    public static readonly string[] Caches = ["array", "database", "redis"];
    public static readonly string[] NoDatabaseCaches = ["array", "redis"];
    public static readonly string[] Queues = ["sync", "database", "redis"];
    public static readonly string[] NoDatabaseQueues = ["sync", "redis"];
    public static readonly string[] Mailers = ["log", "array", "smtp", "sendgrid"];

    public string Target { get; init; } = string.Empty;
    public string Database { get; init; } = "postgres";
    public string DatabaseDriver => Database == "postgres" ? "pgsql" : Database;

    public string Cache { get; init; } = "array";
    public string Queue { get; init; } = "sync";
    public string Mail { get; init; } = "log";
    public bool InitializeGit { get; init; }
    public string Branch { get; init; } = "main";
    public bool Force { get; init; }
    public bool NoInteraction { get; init; }
    public bool NoInstall { get; init; }
    public string FrameworkVersion { get; init; } = DefaultVersion();
    public string? Source { get; init; }

    public bool DatabaseSpecified { get; init; }
    public bool CacheSpecified { get; init; }
    public bool QueueSpecified { get; init; }
    public bool MailSpecified { get; init; }
    public bool GitSpecified { get; init; }

    public static string DefaultVersion()
    {
        var info = typeof(InstallerOptions).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(info))
        {
            var plus = info.IndexOf('+', StringComparison.Ordinal);
            return plus > 0 ? info[..plus] : info;
        }
        return typeof(InstallerOptions).Assembly.GetName().Version?.ToString(3) ?? "0.5.1";
    }

    public static string ValidateChoice(string option, string value, string[] allowed)
    {
        var trimmed = InstallerValidator.RequireNonEmpty($"--{option}", value);
        var matched = allowed.FirstOrDefault(item => string.Equals(item, trimmed, StringComparison.OrdinalIgnoreCase));
        return matched ?? throw new InvalidDataException($"Invalid value '{value}' for --{option}. Allowed: {string.Join(", ", allowed)}.");
    }

    public static string ToNamespace(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new InvalidDataException("Project name must not be empty.");
        var builder = new StringBuilder();
        var capitalize = true;
        foreach (var ch in name)
        {
            if (!char.IsAsciiLetterOrDigit(ch))
            {
                capitalize = true;
                continue;
            }
            builder.Append(capitalize ? char.ToUpper(ch, CultureInfo.InvariantCulture) : ch);
            capitalize = false;
        }

        if (builder.Length == 0 || char.IsAsciiDigit(builder[0]))
            throw new InvalidDataException($"Project name '{name}' must contain an ASCII letter and not start with a digit.");
        var result = builder.ToString();
        InstallerValidator.ValidateNamespace(name, result);
        return result;
    }
}
