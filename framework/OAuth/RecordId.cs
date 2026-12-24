using Larasharp.Framework.Support;
using System.Diagnostics.CodeAnalysis;

namespace Larasharp.Framework.OAuth;

internal static class RecordId
{
    /// <summary>Creates a lowercase ULID, the form that identifiers have in the database and in URLs.</summary>
    [SuppressMessage("Globalization", "CA1308:Normalize strings to uppercase", Justification = "Framework identifiers are lowercase ASCII.")]
    internal static string Create(DateTimeOffset now) => Str.Ulid(now).ToLowerInvariant();
}
