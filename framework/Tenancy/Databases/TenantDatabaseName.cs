using System.Text.RegularExpressions;

namespace Larasharp.Framework.Tenancy.Databases;

/// <summary>Builds and validates names of tenant databases, which must fit in PostgreSQL's 63-byte limit.</summary>
internal static partial class TenantDatabaseName
{
    internal static void ValidatePrefix(string prefix)
    {
        if (!PrefixPattern().IsMatch(prefix))
            throw new InvalidOperationException("TENANCY_DB_PREFIX must have 1 to 32 lowercase letters, digits, or underscores, and start with a letter.");
    }

    /// <summary>Joins the prefix and the code. Codes have no underscore, so two codes never give the same name.</summary>
    internal static string Build(string prefix, string code) =>
        Validate(prefix + Tenant.ValidateCode(code).Replace('-', '_'));

    /// <summary>Returns a name only when it is safe in a statement and in a file path.</summary>
    internal static string Validate(string name) =>
        NamePattern().IsMatch(name) ? name : throw new ArgumentException($"'{name}' is not a valid tenant database name.", nameof(name));

    [GeneratedRegex(@"^[a-z][a-z0-9_]{0,31}\z", RegexOptions.CultureInvariant)]
    private static partial Regex PrefixPattern();

    [GeneratedRegex(@"^[a-z][a-z0-9_]{0,62}\z", RegexOptions.CultureInvariant)]
    private static partial Regex NamePattern();
}
