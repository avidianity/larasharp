using Larasharp.Framework.Database.Migrations;
using System.Text;
using System.Text.Json;

namespace Larasharp.Framework.Tenancy.Cells;

/// <summary>Writes the description of one version of the application as JSON.</summary>
internal static class CellDescription
{
    internal static string Write(
        string version,
        IEnumerable<(string Setting, IReadOnlyList<string> Fingerprints)> keys,
        IEnumerable<string> jobs,
        IEnumerable<MigrationFile> central,
        IEnumerable<MigrationFile> tenant)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("version", version);
            writer.WriteStartObject("keys");
            foreach (var (setting, fingerprints) in keys)
                WriteTexts(writer, setting, fingerprints);
            writer.WriteEndObject();
            WriteTexts(writer, "jobs", jobs);
            writer.WriteStartObject("migrations");
            WriteMigrations(writer, "central", central);
            WriteMigrations(writer, "tenant", tenant);
            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
    }

    private static void WriteTexts(Utf8JsonWriter writer, string name, IEnumerable<string> values)
    {
        writer.WriteStartArray(name);
        foreach (var value in values)
            writer.WriteStringValue(value);
        writer.WriteEndArray();
    }

    private static void WriteMigrations(Utf8JsonWriter writer, string name, IEnumerable<MigrationFile> migrations)
    {
        writer.WriteStartArray(name);
        foreach (var migration in migrations)
        {
            writer.WriteStartObject();
            writer.WriteString("name", migration.Name);
            writer.WriteString("checksum", migration.Checksum);
            writer.WriteString("sql", migration.UpSql);
            writer.WriteBoolean("no_transaction", migration.NoTransaction);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }
}
