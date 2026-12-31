using System.Buffers;
using System.Collections.Frozen;
using System.Text.RegularExpressions;

namespace Larasharp.Installer;

internal static partial class InstallerValidator
{
    private static readonly char[] PathSeparators = ['/', '\\'];
    private static readonly SearchValues<char> InvalidSegmentChars = SearchValues.Create(['<', '>', '"', '|', '?', '*', ':']);
    private static readonly SearchValues<char> InvalidBranchChars = SearchValues.Create(['~', '^', ':', '?', '*', '[', '\\']);

    private static readonly FrozenSet<string> ReservedNamespaces = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "Application",
        "Console",
        "File",
        "Guid",
        "Http",
        "Larasharp",
        "Microsoft",
        "Middleware",
        "Packages",
        "Path",
        "Program",
        "Providers",
        "StarterTests",
        "System",
        "Task",
        "TestApi",
        "Xunit",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    private static readonly FrozenSet<string> ReservedDeviceNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    public static void ValidateTargetPath(string target)
    {
        if (string.IsNullOrWhiteSpace(target))
            throw new InvalidDataException("Project name must not be empty.");
        if (ContainsControlChar(target))
            throw new InvalidDataException($"Target path '{target}' contains control characters.");

        var segments = target.Split(PathSeparators);
        for (var i = 0; i < segments.Length; i++)
            ValidateSegment(target, segments[i], allowDrivePrefix: i == 0 && segments.Length > 1);
    }

    public static void ValidateNamespace(string rawName, string resolvedNamespace)
    {
        if (ReservedNamespaces.Contains(resolvedNamespace))
            throw new InvalidDataException($"Project name '{rawName}' resolves to reserved namespace '{resolvedNamespace}'.");
    }

    public static string ValidateBranch(string value)
    {
        var branch = RequireNonEmpty("--branch", value);
        if (HasInvalidBranchEdges(branch) || HasInvalidBranchContent(branch))
            throw new InvalidDataException($"Invalid Git branch name '{value}'.");
        return branch;
    }

    public static string ValidateFrameworkVersion(string value)
    {
        var version = RequireNonEmpty("--framework-version", value);
        if (!SemVerPattern().IsMatch(version))
            throw new InvalidDataException($"Invalid framework version '{value}'. Expected a semantic version such as '0.1.0'.");
        return version;
    }

    public static string ValidateSource(string value)
    {
        var source = RequireNonEmpty("--source", value);
        if (ContainsControlChar(source))
            throw new InvalidDataException($"Invalid NuGet source '{value}'.");
        if (source.Contains("://", StringComparison.Ordinal) && !IsValidSourceUri(source))
            throw new InvalidDataException($"Invalid NuGet source URI '{value}'. Allowed schemes: http, https, file.");
        return source;
    }

    public static string? ResolveSource(string? source, string workingDirectory)
    {
        if (string.IsNullOrWhiteSpace(source))
            return null;
        if (source.Contains("://", StringComparison.Ordinal) || Path.IsPathRooted(source))
            return source;
        return Path.GetFullPath(source, workingDirectory);
    }

    public static bool IsLocalSource(string? source)
    {
        if (string.IsNullOrWhiteSpace(source))
            return false;
        return !(Uri.TryCreate(source, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https");
    }

    public static void ValidateCompatibility(InstallerOptions options)
    {
        if (options.Database != "none")
            return;
        if (options.Cache == "database")
            throw new InvalidDataException("Cache store 'database' cannot be used with --database=none. Choose --database sqlite or --database postgres.");
        if (options.Queue == "database")
            throw new InvalidDataException("Queue connection 'database' cannot be used with --database=none. Choose --database sqlite or --database postgres.");
    }

    public static string RequireNonEmpty(string flag, string value) =>
        string.IsNullOrWhiteSpace(value)
            ? throw new InvalidDataException($"Option '{flag}' must not be empty.")
            : value.Trim();

    private static void ValidateSegment(string target, string segment, bool allowDrivePrefix)
    {
        if (segment.Length == 0 || (allowDrivePrefix && IsWindowsDrivePrefix(segment)))
            return;
        if (segment == "..")
            throw new InvalidDataException($"Target path '{target}' must not contain '..' segments.");
        if (segment.AsSpan().ContainsAny(InvalidSegmentChars))
            throw new InvalidDataException($"Target path '{target}' contains invalid path characters.");
        if (IsReservedDeviceName(segment))
            throw new InvalidDataException($"Target path '{target}' contains reserved name '{segment}'.");
    }

    private static bool IsWindowsDrivePrefix(string segment) =>
        OperatingSystem.IsWindows() && segment.Length == 2 && char.IsAsciiLetter(segment[0]) && segment[1] == ':';

    private static bool IsReservedDeviceName(string segment)
    {
        var trimmed = segment.TrimEnd(' ', '.');
        var dot = trimmed.IndexOf('.', StringComparison.Ordinal);
        var stem = dot >= 0 ? trimmed[..dot] : trimmed;
        return ReservedDeviceNames.Contains(stem);
    }

    private static bool HasInvalidBranchEdges(string branch) =>
        branch == "@"
        || branch[0] is '-' or '.' or '/'
        || branch[^1] is '/' or '.'
        || branch.EndsWith(".lock", StringComparison.OrdinalIgnoreCase);

    private static bool HasInvalidBranchContent(string branch) =>
        branch.Contains("..", StringComparison.Ordinal)
        || branch.Contains("//", StringComparison.Ordinal)
        || branch.Contains("@{", StringComparison.Ordinal)
        || branch.Contains("/.", StringComparison.Ordinal)
        || branch.Contains(".lock/", StringComparison.OrdinalIgnoreCase)
        || branch.AsSpan().ContainsAny(InvalidBranchChars)
        || HasWhitespaceOrControl(branch);

    private static bool IsValidSourceUri(string source) =>
        Uri.TryCreate(source, UriKind.Absolute, out var uri)
        && uri.Scheme is "http" or "https" or "file";

    private static bool ContainsControlChar(string value)
    {
        foreach (var ch in value)
        {
            if (ch < ' ' || ch == '\x7f')
                return true;
        }
        return false;
    }

    private static bool HasWhitespaceOrControl(string value)
    {
        foreach (var ch in value)
        {
            if (ch <= ' ' || ch == '\x7f' || char.IsWhiteSpace(ch))
                return true;
        }
        return false;
    }

    [GeneratedRegex(@"^\d+\.\d+\.\d+(?:\.\d+)?(?:-[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*)?(?:\+[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*)?$", RegexOptions.CultureInvariant)]
    private static partial Regex SemVerPattern();
}
