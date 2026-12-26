using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Support;
using Larasharp.Framework.Tenancy.Databases.Moves;
using Npgsql;

namespace Larasharp.Tests.Integration.Tenancy.Cells.Control.Databases;

/// <summary>One PostgreSQL server with a control login that is no administrator, two cells, and databases to copy from.</summary>
internal sealed class CopyServer(string administrator, string suffix)
{
    internal const string Password = "Secret-Pa55-word";

    internal string Control => $"control_{suffix}";

    internal string CellA => $"cell_a_{suffix}";

    internal string CellB => $"cell_b_{suffix}";

    /// <summary>Gets the database with every kind of object. Tests copy it and never change it.</summary>
    internal string Rich => $"rich_{suffix}";

    /// <summary>Gets a small database, for tests that copy many times.</summary>
    internal string Small => $"small_{suffix}";

    /// <param name="reader">A role that has rights, with the same name on both servers.</param>
    internal async Task PrepareAsync(string reader)
    {
        await RunAsync("postgres", $"create role {Control} login password '{Password}' createdb createrole; create role {reader}").ConfigureAwait(false);
        foreach (var cell in (string[])[CellA, CellB])
        {
            await RunAsync(
                "postgres",
                $"create role {cell} login password '{Password}'; grant {cell} to {Control} with inherit true, set true",
                Control).ConfigureAwait(false);
        }

        foreach (var (name, schema) in ((string, string)[])[(Rich, RichSchema.Write(reader)), (Small, RichSchema.Small)])
        {
            await RunAsync("postgres", $"create database {name}", Control).ConfigureAwait(false);
            await RunAsync(name, $"grant create on schema public to {CellA}", Control).ConfigureAwait(false);
            await RunAsync("postgres", $"grant create on database {name} to {CellA}", Control).ConfigureAwait(false);
            await RunAsync(name, schema, CellA).ConfigureAwait(false);
        }
    }

    internal async Task RemoveAsync(string reader)
    {
        foreach (var name in await RunAsync("postgres", $"select datname from pg_database where datdba = '{Control}'::regrole").ConfigureAwait(false))
            await RunAsync("postgres", $"drop database {name} with (force)").ConfigureAwait(false);
        foreach (var role in (string[])[CellA, CellB, Control, reader])
            await RunAsync("postgres", $"drop role {role}").ConfigureAwait(false);
    }

    internal Task<string[]> RunAsync(string database, string sql, string? login = null) => CellApp.QueryAsync(sql, AddressOf(database, login));

    /// <summary>Gets a connection string without a pool, except for the administrator in the database that no test removes. Without a login, it is the one of an administrator. The driver cannot load a type whose name contains a dot.</summary>
    internal string AddressOf(string database, string? login = null)
    {
        var address = new NpgsqlConnectionStringBuilder(administrator) { Database = database, Pooling = login is null && database == "postgres", IncludeErrorDetail = true, ["Server Compatibility Mode"] = "NoTypeLoading" };
        if (login is not null)
            (address.Username, address.Password) = (login, Password);
        return address.ConnectionString;
    }

    /// <summary>Gets the database as the control tool knows it.</summary>
    internal TenantDatabase Open(string database, string cell)
    {
        var address = new NpgsqlConnectionStringBuilder(administrator);
        return new TenantDatabase(new DatabaseConnectionOptions("control", "pgsql", address.Host!, address.Port, database, Control, new Secret(Password)), cell);
    }
}
