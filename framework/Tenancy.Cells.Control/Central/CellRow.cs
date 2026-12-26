using Larasharp.Framework.Database;
using Larasharp.Framework.Tenancy.Descriptions;
using Larasharp.Framework.Tenancy.Exceptions;
using System.Data.Common;

namespace Larasharp.Framework.Tenancy.Central;

/// <summary>A row of <c>framework.cells</c>.</summary>
/// <param name="Id">The id of the cell.</param>
/// <param name="Name">The name, which never changes.</param>
/// <param name="Status">One of <c>creating</c>, <c>active</c>, <c>draining</c> and <c>retired</c>.</param>
/// <param name="VersionLine">The first two numbers of its versions.</param>
/// <param name="Version">The version that gets the requests, or null before the first one.</param>
/// <param name="ApiUrl">The address of its web processes, or null before the first version.</param>
/// <param name="DatabaseServer">The host and port of the server of its tenant databases, or null for the server of the central database.</param>
/// <param name="DatabaseLogin">The PostgreSQL login that owns the objects in its tenant databases.</param>
/// <param name="StoredDescription">The JSON that <see cref="ReadDescription"/> reads.</param>
internal sealed record CellRow(
    Guid Id,
    string Name,
    string Status,
    string VersionLine,
    string? Version,
    string? ApiUrl,
    string? DatabaseServer,
    string? DatabaseLogin,
    string? StoredDescription)
{
    /// <summary>Gets how the control tool learns again what the running version is.</summary>
    internal string DescribeAgain =>
        $"Start version {Version} at another address, and switch to it with 'cell:switch' and the output of its 'cell:describe'.";

    /// <summary>
    /// Reads what the version printed about itself, without the SQL of its migrations, or returns null before the first version.
    /// Only a command that needs it calls this, so one bad description does not stop the commands for other cells.
    /// </summary>
    internal ApplicationDescription? ReadDescription() =>
        StoredDescription is null ? null : ApplicationDescription.ParseStored(Name, StoredDescription);

    internal static Task<List<CellRow>> ListAsync(EmbeddedSql sql, CancellationToken cancellationToken) =>
        sql.ListAsync("list_cells", Read, cancellationToken, ("name", null));

    /// <exception cref="TenancyException">There is no cell with this name.</exception>
    internal static async Task<CellRow> GetAsync(EmbeddedSql sql, string name, CancellationToken cancellationToken) =>
        await sql.FirstAsync("list_cells", Read, cancellationToken, ("name", name)).ConfigureAwait(false)
        ?? throw new TenancyException($"There is no cell '{name}'.");

    private static CellRow Read(DbDataReader reader) => new(
        reader.Get<Guid>(0),
        reader.GetString(1),
        reader.GetString(2),
        reader.GetString(3),
        Text(reader, 4),
        Text(reader, 5),
        Text(reader, 6),
        Text(reader, 7),
        Text(reader, 8));

    private static string? Text(DbDataReader reader, int column) => reader.IsDBNull(column) ? null : reader.GetString(column);
}
