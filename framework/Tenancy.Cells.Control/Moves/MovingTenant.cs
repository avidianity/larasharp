using Larasharp.Framework.Database;
using Larasharp.Framework.Tenancy.Exceptions;

namespace Larasharp.Framework.Tenancy.Moves;

/// <summary>The tenant that an operator wants to move.</summary>
/// <param name="Id">The id of the tenant.</param>
/// <param name="Code">The permanent short name.</param>
/// <param name="Database">The database that it uses.</param>
/// <param name="Cell">The id of the cell that serves it.</param>
internal sealed record MovingTenant(Guid Id, string Code, string Database, Guid Cell)
{
    /// <exception cref="TenancyException">The tenant does not exist, or cannot move at the moment.</exception>
    internal static async Task<MovingTenant> GetAsync(EmbeddedSql sql, string code, CancellationToken cancellationToken)
    {
        var found = await sql.FirstAsync(
            "find_moving_tenant",
            static reader => new
            {
                Id = reader.Get<Guid>(0),
                Code = reader.GetString(1),
                Status = reader.GetString(2),
                Database = reader.GetString(3),
                Cell = reader.GetNullable<Guid>(4),
                IsMoving = reader.GetBoolean(5),
            },
            cancellationToken,
            ("code", code)).ConfigureAwait(false);
        return found switch
        {
            null => throw new TenancyException($"There is no tenant '{code}'."),
            { Status: "provisioning" } => throw new TenancyException($"Tenant '{code}' is not finished yet, so it cannot move."),
            { Cell: null } => throw new TenancyException($"Tenant '{code}' has no cell."),
            { IsMoving: true } => throw new TenancyException($"Another move of tenant '{code}' is not finished."),
            _ => new MovingTenant(found.Id, found.Code, found.Database, found.Cell.Value),
        };
    }
}
