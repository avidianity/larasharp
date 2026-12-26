using Larasharp.Framework.Tenancy.Central;
using System.Buffers;
using System.Text;
using System.Text.Json;

namespace Larasharp.Framework.Tenancy.Cells;

/// <summary>The output of <c>cell:list --json</c>, for the scripts of the operator.</summary>
internal static class CellListJson
{
    internal static string Write(IEnumerable<(CellRow Cell, CellUse Use)> cells)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartArray();
            foreach (var (cell, use) in cells)
                Write(writer, cell, use);
            writer.WriteEndArray();
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static void Write(Utf8JsonWriter writer, CellRow cell, CellUse use)
    {
        writer.WriteStartObject();
        writer.WriteString("id", cell.Id);
        writer.WriteString("name", cell.Name);
        writer.WriteString("status", cell.Status);
        writer.WriteString("version_line", cell.VersionLine);
        writer.WriteString("version", cell.Version);
        writer.WriteString("url", cell.ApiUrl);
        writer.WriteString("server", cell.DatabaseServer);
        writer.WriteString("login", CellLogins.NameOf(cell));
        writer.WriteNumber("tenants", use.Tenants);
        writer.WriteNumber("moves", use.Moves);
        writer.WriteNumber("jobs", use.Jobs);
        writer.WriteNumber("failed_jobs", use.FailedJobs);
        writer.WriteStartArray("processes");
        foreach (var process in use.Processes)
        {
            writer.WriteStartObject();
            writer.WriteString("id", process.Id);
            writer.WriteString("role", process.Role);
            writer.WriteString("host", process.Host);
            writer.WriteString("version", process.Version);
            writer.WriteBoolean("answers", CellUse.IsAlive(process));
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
    }
}
