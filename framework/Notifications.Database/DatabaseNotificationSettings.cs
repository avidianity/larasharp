using Larasharp.Framework.Configuration;
using Larasharp.Framework.Configuration.Contracts;

namespace Larasharp.Framework.Notifications;

/// <summary>Configures where the database notification migration is published and checked.</summary>
public sealed record DatabaseNotificationSettings : ISettings<DatabaseNotificationSettings>
{
    internal const string CentralFolder = "database/migrations";
    internal const string MigrationFolderKey = "NOTIFICATIONS_MIGRATION_FOLDER";

    /// <inheritdoc />
    public static string Section => "notifications_database";

    /// <summary>
    /// Gets or sets the migration folder relative to the application root, without the driver name.
    /// Set this to <c>database/tenant/migrations</c> when notifications live in tenant databases.
    /// </summary>
    public string MigrationFolder { get; set; } = CentralFolder;

    /// <summary>Gets the normalized relative migration folder.</summary>
    internal string NormalizedMigrationFolder => Normalize(MigrationFolder);

    /// <summary>Gets whether the notifications table lives in the central database.</summary>
    internal bool IsCentralTable => string.Equals(NormalizedMigrationFolder, CentralFolder, StringComparison.Ordinal);

    /// <inheritdoc />
    public static DatabaseNotificationSettings Read(Env env)
    {
        ArgumentNullException.ThrowIfNull(env);
        return new DatabaseNotificationSettings
        {
            MigrationFolder = env.String(MigrationFolderKey, CentralFolder),
        };
    }

    /// <inheritdoc />
    public void Check(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        var current = services.GetService<DatabaseNotificationSettings>() ?? this;
        var raw = current.MigrationFolder?.Trim() ?? "";
        var folder = Normalize(raw);
        if (folder.Length == 0 || Path.IsPathRooted(raw) || raw[0] is '/' or '\\' || HasParentSegment(folder))
            throw SettingsError.Of(MigrationFolderKey, "must be a relative folder inside the application.");
    }

    internal static string Normalize(string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder))
            return "";
        var text = folder.Trim().Replace('\\', '/');
        List<string> parts = [];
        var start = 0;
        while (start <= text.Length)
        {
            var offset = text.AsSpan(start).IndexOf('/');
            var segment = offset < 0 ? text[start..] : text.Substring(start, offset);
            if (segment.Length > 0 && segment != ".")
                parts.Add(segment);
            if (offset < 0)
                break;
            start += offset + 1;
        }
        return string.Join('/', parts);
    }

    private static bool HasParentSegment(string folder) =>
        folder == ".."
        || folder.StartsWith("../", StringComparison.Ordinal)
        || folder.EndsWith("/..", StringComparison.Ordinal)
        || folder.Contains("/../", StringComparison.Ordinal);
}
