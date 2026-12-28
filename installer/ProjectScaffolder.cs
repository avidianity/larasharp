using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;

namespace Larasharp.Installer;

internal static class ProjectScaffolder
{
    private const string Prefix = "starter/";

    public static (string TargetDirectory, string Namespace) ResolveTarget(string workingDirectory, string target)
    {
        InstallerValidator.ValidateTargetPath(target);
        var normalized = target.Replace('\\', Path.DirectorySeparatorChar);
        var fullPath = normalized == "."
            ? Path.GetFullPath(workingDirectory)
            : Path.GetFullPath(Path.Combine(workingDirectory, normalized));
        var trimmed = Path.TrimEndingDirectorySeparator(fullPath);
        var rawName = Path.GetFileName(trimmed);
        if (string.IsNullOrEmpty(rawName))
            throw new InvalidDataException($"Target path '{target}' must not be a filesystem root.");
        var ns = InstallerOptions.ToNamespace(rawName);
        return (trimmed, ns);
    }

    public static void ValidateTargetDirectory(string targetDirectory, bool force)
    {
        if (File.Exists(targetDirectory))
            throw new InvalidDataException($"Target path '{targetDirectory}' already exists as a file.");
        if (Directory.Exists(targetDirectory) && Directory.EnumerateFileSystemEntries(targetDirectory).Any() && !force)
            throw new InvalidDataException($"Directory '{targetDirectory}' is not empty. Use --force to overwrite.");
    }

    public static async Task ScaffoldAsync(string targetDirectory, string appNamespace, InstallerOptions options)
    {
        ValidateTargetDirectory(targetDirectory, options.Force);

        Directory.CreateDirectory(targetDirectory);
        var assembly = typeof(ProjectScaffolder).Assembly;
        var resources = assembly.GetManifestResourceNames()
            .Where(name => name.StartsWith(Prefix, StringComparison.Ordinal))
            .OrderBy(name => name, StringComparer.Ordinal);

        foreach (var resource in resources)
        {
            var relative = resource[Prefix.Length..].Replace('\\', '/');
            if (relative.StartsWith("database/migrations/", StringComparison.Ordinal)
                && !relative.StartsWith(options.Database == "sqlite" ? "database/migrations/sqlite/" : "database/migrations/pgsql/", StringComparison.Ordinal))
                continue;
            using var stream = assembly.GetManifestResourceStream(resource)
                ?? throw new InvalidDataException($"Missing embedded starter resource '{resource}'.");
            using var reader = new StreamReader(stream);
            var content = await reader.ReadToEndAsync().ConfigureAwait(false);
            content = CustomizeFile(relative, content, appNamespace, options);
            await WriteFileAsync(targetDirectory, relative, content).ConfigureAwait(false);
        }

        await WriteProjectFilesAsync(targetDirectory, appNamespace, options).ConfigureAwait(false);
    }

    private static string CustomizeFile(string relative, string content, string appNamespace, InstallerOptions options)
    {
        if (relative == ".env.example")
            content = CustomizeEnv(content, appNamespace, options, generateKey: false);
        else if (relative.EndsWith(".cs", StringComparison.Ordinal) || relative == "contract/openapi.json")
            content = RewriteNamespaces(content, appNamespace);
        if (relative == "config/DatabaseConfig.cs" && options.Database == "none")
            content = content.Replace("env.String(\"DB_CONNECTION\", \"pgsql\")", "env.OptionalString(\"DB_CONNECTION\")", StringComparison.Ordinal);
        return content;
    }

    private static async Task WriteProjectFilesAsync(string targetDirectory, string ns, InstallerOptions options)
    {
        var envExample = await File.ReadAllTextAsync(Path.Combine(targetDirectory, ".env.example")).ConfigureAwait(false);
        await WriteProtectedFileAsync(targetDirectory, ".env", CustomizeEnv(envExample, ns, options, generateKey: true)).ConfigureAwait(false);
        await WriteFileAsync(targetDirectory, $"{ns}.slnx", ProjectTemplates.Solution(ns) + "\n").ConfigureAwait(false);
        await WriteFileAsync(targetDirectory, "Directory.Build.props", ProjectTemplates.BuildProps() + "\n").ConfigureAwait(false);
        await WriteFileAsync(targetDirectory, "Directory.Packages.props", ProjectTemplates.PackagesProps(options) + "\n").ConfigureAwait(false);
        await WriteFileAsync(targetDirectory, $"app/{ns}.App.csproj", ProjectTemplates.AppProject(ns, options) + "\n").ConfigureAwait(false);
        await WriteFileAsync(targetDirectory, $"tests/{ns}.Tests.csproj", ProjectTemplates.TestsProject(ns) + "\n").ConfigureAwait(false);
        await WriteFileAsync(targetDirectory, "tests/Support/Http/TestApi.cs", ProjectTemplates.TestApiHelper(ns) + "\n").ConfigureAwait(false);
        await WriteFileAsync(targetDirectory, "tests/Feature/StarterTests.cs", ProjectTemplates.StarterTests(ns) + "\n").ConfigureAwait(false);
        await WriteFileAsync(targetDirectory, "tests/Unit/ExampleUnitTests.cs", ProjectTemplates.ExampleUnitTests(ns) + "\n").ConfigureAwait(false);
        await WriteFileAsync(targetDirectory, ".gitignore", ProjectTemplates.GitIgnore() + "\n").ConfigureAwait(false);
        await WriteFileAsync(targetDirectory, "README.md", ProjectTemplates.Readme(ns) + "\n").ConfigureAwait(false);
        await WriteFileAsync(targetDirectory, "storage/app/.gitignore", ProjectTemplates.StorageGitIgnore() + "\n").ConfigureAwait(false);
        await WriteFileAsync(targetDirectory, "storage/framework/.gitignore", ProjectTemplates.StorageGitIgnore() + "\n").ConfigureAwait(false);
        await WriteFileAsync(targetDirectory, "storage/logs/.gitignore", ProjectTemplates.StorageGitIgnore() + "\n").ConfigureAwait(false);
        if (options.Database == "sqlite")
        {
            Directory.CreateDirectory(Path.Combine(targetDirectory, "database", "migrations", "sqlite"));
            await WriteFileAsync(targetDirectory, "database/migrations/sqlite/20260101000000_sqlite_starter.sql", ProjectTemplates.SqliteStarterMigration() + "\n").ConfigureAwait(false);
        }
        else
        {
            Directory.CreateDirectory(Path.Combine(targetDirectory, "database", "migrations", "pgsql"));
        }
        Directory.CreateDirectory(Path.Combine(targetDirectory, "app", "Console", "Commands"));
        if (!string.IsNullOrWhiteSpace(options.Source))
            await WriteFileAsync(targetDirectory, "NuGet.Config", ProjectTemplates.NuGetConfig(options.Source) + "\n").ConfigureAwait(false);
    }

    internal static string RewriteNamespaces(string content, string appNamespace) => content
        .Replace("Larasharp.App", $"{appNamespace}.App", StringComparison.Ordinal)
        .Replace("Larasharp.Tests", $"{appNamespace}.Tests", StringComparison.Ordinal);

    internal static string CustomizeEnv(string template, string appNamespace, InstallerOptions options, bool generateKey)
    {
        var lines = new List<string>();
        foreach (var raw in template.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            if (IsOptionalSetting(raw))
                continue;
            if (options.Database == "none" && raw.StartsWith("DB_", StringComparison.Ordinal))
                continue;
            if (options.Database == "sqlite" && IsPostgresOnlyDbLine(raw))
                continue;
            if (options.Database == "sqlite" && raw.StartsWith("DB_DATABASE=", StringComparison.Ordinal))
            {
                lines.Add("DB_CONNECTION=sqlite");
                lines.Add("DB_DATABASE=database/database.sqlite");
                continue;
            }
            lines.Add(RewriteEnvLine(raw, appNamespace, options, generateKey));
        }
        return string.Join('\n', lines);
    }

    private static bool IsOptionalSetting(string line) =>
        line.StartsWith("OTEL_", StringComparison.Ordinal)
        || line.StartsWith("# LOG_OTEL_", StringComparison.Ordinal)
        || line.StartsWith("# LOG_OPENTELEMETRY_", StringComparison.Ordinal)
        || line.StartsWith("# AZURE_", StringComparison.Ordinal)
        || line.StartsWith("# PUSHER_", StringComparison.Ordinal)
        || line.StartsWith("# REVERB_", StringComparison.Ordinal)
        || line.StartsWith("# BROADCAST_REDIS_", StringComparison.Ordinal)
        || line.StartsWith("# ARGON_", StringComparison.Ordinal);

    private static bool IsPostgresOnlyDbLine(string line) =>
        line.StartsWith("DB_CONNECTION=", StringComparison.Ordinal)
        || line.StartsWith("DB_HOST=", StringComparison.Ordinal)
        || line.StartsWith("DB_PORT=", StringComparison.Ordinal)
        || line.StartsWith("DB_USERNAME=", StringComparison.Ordinal)
        || line.StartsWith("DB_PASSWORD=", StringComparison.Ordinal);

    private static string RewriteEnvLine(string line, string appNamespace, InstallerOptions options, bool generateKey) =>
        RewriteSecretLine(line, generateKey)
        ?? RewriteMailLine(line, options.Mail)
        ?? RewriteDriverLine(line, appNamespace, options)
        ?? line;

    private static string? RewriteSecretLine(string line, bool generateKey)
    {
        if (!generateKey)
            return null;
        if (line is "# APP_KEY=" or "APP_KEY=")
            return $"APP_KEY=base64:{Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))}";
        if (line.StartsWith("FILESYSTEM_KEY=", StringComparison.Ordinal))
            return $"FILESYSTEM_KEY={Convert.ToHexString(RandomNumberGenerator.GetBytes(32))}";
        return null;
    }

    private static string? RewriteDriverLine(string line, string appNamespace, InstallerOptions options)
    {
        if (line.StartsWith("APP_NAME=", StringComparison.Ordinal))
            return $"APP_NAME={appNamespace}";
        if (line.StartsWith("DB_DATABASE=", StringComparison.Ordinal))
            return $"DB_DATABASE={ToSnakeCase(appNamespace)}";
        if (line.StartsWith("DB_USERNAME=", StringComparison.Ordinal))
            return $"DB_USERNAME={ToSnakeCase(appNamespace)}";
        if (line.StartsWith("CACHE_STORE=", StringComparison.Ordinal))
            return $"CACHE_STORE={options.Cache}";
        if (line.StartsWith("QUEUE_CONNECTION=", StringComparison.Ordinal))
            return $"QUEUE_CONNECTION={options.Queue}";
        if (line.StartsWith("MAIL_MAILER=", StringComparison.Ordinal))
            return $"MAIL_MAILER={options.Mail}";
        if (line == "# REDIS_CONNECTION=localhost:6379")
            return options.Cache == "redis" || options.Queue == "redis"
                ? "REDIS_CONNECTION=localhost:6379"
                : "# REDIS_CONNECTION=localhost:6379 (requires Larasharp.Redis)";
        return null;
    }

    private static string ToSnakeCase(string pascalName)
    {
        var result = new System.Text.StringBuilder(pascalName.Length + 4);
        for (var i = 0; i < pascalName.Length; i++)
        {
            var current = pascalName[i];
            if (char.IsAsciiLetterUpper(current))
            {
                if (i > 0 && (char.IsAsciiLetterLower(pascalName[i - 1])
                    || (i + 1 < pascalName.Length && char.IsAsciiLetterLower(pascalName[i + 1]))))
                {
                    result.Append('_');
                }
                result.Append(char.ToLowerInvariant(current));
            }
            else
            {
                result.Append(current);
            }
        }
        return result.ToString();
    }

    private static string? RewriteMailLine(string line, string mail) => mail switch
    {
        "smtp" when line == "# MAIL_FROM_ADDRESS=" => "MAIL_FROM_ADDRESS=hello@example.test",
        "smtp" when line == "# MAIL_HOST=" => "MAIL_HOST=localhost",
        "smtp" when line == "# MAIL_PORT=587" => "MAIL_PORT=587",
        "smtp" when line == "# MAIL_STARTTLS=true" => "MAIL_STARTTLS=true",
        "sendgrid" when line == "# MAIL_FROM_ADDRESS=" => "MAIL_FROM_ADDRESS=hello@example.test",
        "sendgrid" when line == "# SENDGRID_API_KEY=" => "SENDGRID_API_KEY=replace-with-sendgrid-api-key",
        _ => null,
    };

    private static async Task WriteProtectedFileAsync(string root, string relative, string content)
    {
        var path = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (File.Exists(path) || new FileInfo(path).LinkTarget is not null)
            File.Delete(path);
        using var stream = OperatingSystem.IsWindows()
            ? OpenWindowsOwnerOnly(path)
            : new FileStream(path, new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                Share = FileShare.None,
                UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
            });
        using var writer = new StreamWriter(stream);
        await writer.WriteAsync(content).ConfigureAwait(false);
    }

    [SupportedOSPlatform("windows")]
    private static FileStream OpenWindowsOwnerOnly(string path)
    {
        using var identity = WindowsIdentity.GetCurrent();
        var user = identity.User ?? throw new UnauthorizedAccessException("Unable to determine current Windows user.");
        var security = new FileSecurity();
        security.SetOwner(user);
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.ResetAccessRule(new FileSystemAccessRule(user, FileSystemRights.FullControl, AccessControlType.Allow));
        return FileSystemAclExtensions.Create(new FileInfo(path), FileMode.CreateNew, FileSystemRights.Write,
            FileShare.None, 4096, FileOptions.None, security);
    }

    private static async Task WriteFileAsync(string root, string relative, string content)
    {
        var path = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, content).ConfigureAwait(false);
    }
}
