using Larasharp.Framework.Configuration;
using System.Text.Json;

namespace Larasharp.Framework.Logging;

/// <summary>Live filtering criteria for <see cref="LogFiles.PailAsync(TextWriter, PailFilter?, CancellationToken)"/>.</summary>
public sealed record PailFilter(Severity? Level = null, string? Filter = null, string? Actor = null)
{
    /// <summary>True when no level, text, or actor filter criteria are set.</summary>
    public bool IsEmpty =>
        Level is null && string.IsNullOrEmpty(Filter) && string.IsNullOrEmpty(Actor);

    internal bool Matches(string line)
    {
        if (IsEmpty)
            return true;

        if (!string.IsNullOrEmpty(Filter) && !line.Contains(Filter, StringComparison.OrdinalIgnoreCase))
            return false;

        if (Level is null && string.IsNullOrEmpty(Actor))
            return true;

        return MatchesStructuredFields(line);
    }

    private bool MatchesStructuredFields(string line)
    {
        try
        {
            using var document = JsonDocument.Parse(line);
            var root = document.RootElement;
            return root.ValueKind == JsonValueKind.Object
                && (Level is not { } maxSeverity || MatchesLevel(root, maxSeverity))
                && (string.IsNullOrEmpty(Actor) || MatchesActor(root, Actor));
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool MatchesLevel(JsonElement root, Severity maxSeverity) =>
        root.TryGetProperty(nameof(Level), out var prop)
        && prop.ValueKind == JsonValueKind.String
        && Enum.TryParse<Severity>(prop.GetString(), ignoreCase: true, out var parsed)
        && parsed <= maxSeverity;

    private static bool MatchesActor(JsonElement root, string expectedActor) =>
        root.TryGetProperty(nameof(Actor), out var prop)
        && prop.ValueKind == JsonValueKind.String
        && string.Equals(prop.GetString(), expectedActor, StringComparison.OrdinalIgnoreCase);
}
