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
    /// <summary>Reads the JSON of <c>cell:describe</c>, or the shorter form from <c>framework.cells.description</c>.</summary>
    /// <exception cref="TenancyException">The JSON is broken, incomplete or has a field that this version of the control tool does not know.</exception>
    internal static ApplicationDescription Parse(string json)
    {
        try
        {
            return JsonSerializer.Deserialize(json, DescriptionJson.Default.ApplicationDescription) ?? throw new JsonException("It is empty.");
        }
        catch (JsonException error)
        {
            throw new TenancyException(
                $"The description of the application is not valid: {error.Message} Create it with 'cell:describe', and use the same version of Larasharp in the application and in the control tool.",
                error);
        }
    }

    /// <summary>Writes the form for <c>framework.cells.description</c>, which leaves out the SQL because no later step needs it.</summary>
    internal string WriteWithoutSql()
    {
        var stored = this with { Migrations = new MigrationLists(WithoutSql(Migrations.Central), WithoutSql(Migrations.Tenant)) };
        return JsonSerializer.Serialize(stored, DescriptionJson.Default.ApplicationDescription);
    }

    private static DescribedMigration[] WithoutSql(IReadOnlyList<DescribedMigration> migrations) =>
        [.. migrations.Select(static migration => migration with { Sql = null })];
}
