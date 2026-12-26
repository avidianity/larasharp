namespace Larasharp.Framework.Tenancy.Databases.Moves;

/// <summary>What an operator should know before a move starts.</summary>
/// <param name="Size">The size of the database in bytes. The target server needs at least this much free space, which PostgreSQL does not tell.</param>
/// <param name="IsBetweenServers">True when the copy needs a dump, which takes much longer.</param>
/// <param name="Warnings">Differences that lose nothing, but that the operator should see.</param>
internal sealed record DatabaseCopyReport(long Size, bool IsBetweenServers, IReadOnlyList<string> Warnings);
