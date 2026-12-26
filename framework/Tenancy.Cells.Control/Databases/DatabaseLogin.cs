using Larasharp.Framework.Tenancy.Exceptions;

namespace Larasharp.Framework.Tenancy.Databases;

/// <summary>Checks that the control login may act for the login of a cell, and that rights can stop the login of the cell.</summary>
internal static class DatabaseLogin
{
    /// <summary>Returns true when the login owns a database or a tablespace.</summary>
    internal static async Task<bool> RequireAsync(ServerSession server, string login, CancellationToken cancellationToken)
    {
        var found = await server.Sql.ListAsync(
            "copy_login",
            static reader => (IsAdministrator: reader.GetBoolean(0), IsMember: reader.GetBoolean(1), CanGive: reader.GetBoolean(2), Owns: reader.GetBoolean(3), IsControl: reader.GetBoolean(4)),
            cancellationToken,
            ("login", login)).ConfigureAwait(false);
        return found switch
        {
            [] => throw new TenancyException($"The login '{login}' of the cell does not exist on its server."),
            [{ IsControl: true }] => throw new TenancyException($"The cell uses the login '{login}' of the control tool. Give the cell its own login."),
            [{ IsAdministrator: true }] => throw new TenancyException($"The login '{login}' of the cell is a superuser, and no right can stop it. Use a normal login."),
            [{ IsMember: true, CanGive: true }] => found[0].Owns,
            _ => throw new TenancyException(
                $"The control login may not act for the login '{login}'. Run as an administrator: " +
                $"grant {ServerSession.Quote(login)} to <control login> with admin true, inherit true, set true;"),
        };
    }
}
