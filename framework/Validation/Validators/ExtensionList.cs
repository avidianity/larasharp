namespace Larasharp.Framework.Validation.Validators;

/// <summary>Normalizes non-empty file extensions for extension and MIME-alias validators.</summary>
internal static class ExtensionList
{
    public static string[] Normalize(IEnumerable<string> extensions, string paramName)
    {
        ArgumentNullException.ThrowIfNull(extensions, paramName);
        var normalized = extensions
            .Where(static item => !string.IsNullOrWhiteSpace(item))
            .Select(static item => item.Trim().TrimStart('.'))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (normalized.Length == 0)
        {
            throw new ArgumentException("At least one extension must be provided.", paramName);
        }

        return normalized;
    }
}
