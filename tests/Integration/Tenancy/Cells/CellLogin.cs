namespace Larasharp.Tests.Integration.Tenancy.Cells;

/// <summary>A database login of a cell, without rights of an administrator. Roles belong to the server, so the test removes it.</summary>
internal sealed class CellLogin : IAsyncDisposable
{
    private readonly CellApp app;

    private CellLogin(CellApp app) => this.app = app;

    internal string Name { get; } = $"cell_{Guid.NewGuid():N}";

    internal string Password { get; } = Guid.NewGuid().ToString("N");

    internal static async Task<CellLogin> CreateAsync(CellApp app)
    {
        var login = new CellLogin(app);
        await app.ExecuteAsync($"create role {login.Name} login password '{login.Password}'").ConfigureAwait(false);
        return login;
    }

    /// <summary>Gives the login every object of a tenant database, as the step after a copy does.</summary>
    internal Task OwnAsync(string database) => CellApp.QueryAsync(
        $"""
        do $$
        declare command text;
        begin
            for command in
                select format('alter table %s owner to {Name}', oid::regclass) from pg_class where relkind in ('r', 'p') and relnamespace::regnamespace::text !~ '^(pg_|information_schema$)'
                union all
                select format('alter schema %s owner to {Name}', oid::regnamespace) from pg_namespace where nspname !~ '^(pg_|public$|information_schema$)'
            loop
                execute command;
            end loop;
        end $$
        """,
        app.ServerOf(database));

    /// <summary>Removes the login after the databases that it may own, because the server refuses it before.</summary>
    public async ValueTask DisposeAsync()
    {
        foreach (var database in await app.ExecuteAsync($"select datname from pg_database where datdba = '{Name}'::regrole").ConfigureAwait(false))
            await app.ExecuteAsync($"drop database \"{database}\" with (force)").ConfigureAwait(false);
        await app.ExecuteAsync($"drop owned by {Name}").ConfigureAwait(false);
        await app.ExecuteAsync($"drop role {Name}").ConfigureAwait(false);
    }
}
