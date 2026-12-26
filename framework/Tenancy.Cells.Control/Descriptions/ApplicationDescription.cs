using Larasharp.Framework.Tenancy.Exceptions;
using System.Text.Json;

namespace Larasharp.Framework.Tenancy.Descriptions;

/// <summary>What <c>cell:describe</c> prints about one version of the application.</summary>
/// <param name="Version">The version of the application.</param>
/// <param name="Keys">The fingerprints of the current and previous keys, by the name of their setting.</param>
/// <param name="Jobs">The names of the jobs that this version can run.</param>
/// <param name="Migrations">The migrations of this version.</param>
internal sealed record ApplicationDescription(
    string Version,
    IReadOnlyDictionary<string, IReadOnlyList<string>> Keys,
    IReadOnlyList<string> Jobs,
    MigrationLists Migrations)
{
    /// <summary>Reads the file into which the operator wrote the output of <c>cell:describe</c>.</summary>
    /// <exception cref="TenancyException">The file cannot be read, or <see cref="Parse"/> refuses it.</exception>
    internal static async Task<ApplicationDescription> ReadFileAsync(string file, CancellationToken cancellationToken)
    {
        try
        {
            return Parse(await File.ReadAllTextAsync(file, cancellationToken).ConfigureAwait(false));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw new TenancyException($"The control tool cannot read the file '{file}': {error.Message}", error);
        }
    }

    /// <summary>Reads the JSON of <c>cell:describe</c>, which must come from the same version of Larasharp.</summary>
    /// <exception cref="TenancyException">The JSON is broken, incomplete or has a field that this version of the control tool does not know.</exception>
    internal static ApplicationDescription Parse(string json)
    {
        try
        {
            var description = JsonSerializer.Deserialize(json, DescriptionJson.Default.ApplicationDescription) ?? throw new JsonException("It is empty.");
            RequireTransactions(json);
            return description;
        }
        catch (JsonException error)
        {
            throw new TenancyException(
                $"The description of the application is not valid: {error.Message} Create it with 'cell:describe', and use the same version of Larasharp in the application and in the control tool.",
                error);
        }
    }

    /// <summary>
    /// Reads <c>framework.cells.description</c>, which an older or newer control tool can have written.
    /// It ignores unknown fields, and a missing one is empty. So a check must refuse what it does not find, and never take it for allowed.
    /// </summary>
    /// <exception cref="TenancyException">The JSON has another structure.</exception>
    internal static ApplicationDescription ParseStored(string cell, string json)
    {
        try
        {
            var stored = JsonSerializer.Deserialize(json, StoredDescriptionJson.Default.ApplicationDescription) ?? throw new JsonException("It is empty.");
            return new ApplicationDescription(
                stored.Version ?? "",
                (stored.Keys ?? new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal))
                    .ToDictionary(static key => key.Key, static key => key.Value ?? [], StringComparer.Ordinal),
                stored.Jobs ?? [],
                new MigrationLists(stored.Migrations?.Central ?? [], stored.Migrations?.Tenant ?? []));
        }
        catch (JsonException error)
        {
            throw new TenancyException(
                $"This control tool cannot read the stored description of cell '{cell}': {error.Message} Use the newest version of the control tool.", error);
        }
    }

    /// <summary>Lists what a stored description does not say, so a check does not take it for empty.</summary>
    internal static List<string> FindMissingFields(string json)
    {
        using var document = JsonDocument.Parse(json);
        return [.. ((string[])["keys", "jobs", "migrations"]).Where(field => !document.RootElement.TryGetProperty(field, out var value) || value.ValueKind == JsonValueKind.Null)];
    }

    /// <summary>Writes the form for <c>framework.cells.description</c>, which leaves out the SQL because no later step needs it.</summary>
    internal string WriteWithoutSql()
    {
        var stored = this with { Migrations = new MigrationLists(WithoutSql(Migrations.Central), WithoutSql(Migrations.Tenant)) };
        return JsonSerializer.Serialize(stored, DescriptionJson.Default.ApplicationDescription);
    }

    /// <summary>
    /// An older version of Larasharp does not say whether a migration runs in a transaction. Nobody may guess that,
    /// because the rules for a migration depend on it.
    /// </summary>
    private static void RequireTransactions(string json)
    {
        using var document = JsonDocument.Parse(json);
        foreach (var migration in document.RootElement.GetProperty("migrations").EnumerateObject().SelectMany(static list => list.Value.EnumerateArray()))
        {
            if (!migration.TryGetProperty("no_transaction", out _))
                throw new JsonException($"Migration '{migration.GetProperty("name").GetString()}' has no field 'no_transaction'.");
        }
    }

    private static DescribedMigration[] WithoutSql(IReadOnlyList<DescribedMigration> migrations) =>
        [.. migrations.Select(static migration => migration with { Sql = null })];
}
