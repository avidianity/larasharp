using Larasharp.Framework.Database;

namespace Larasharp.Framework.Tenancy.Central;

/// <summary>Reads a query whose only row answers yes or no.</summary>
internal static class SqlAnswers
{
    internal static async Task<bool> IsTrueAsync(
        this EmbeddedSql sql, string name, CancellationToken cancellationToken, params (string Name, object? Value)[] parameters) =>
        (await sql.ListAsync(name, static reader => reader.GetBoolean(0), cancellationToken, parameters).ConfigureAwait(false)).Single();
}
