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
                select format('alter routine %s owner to {Name}', oid::regprocedure) from pg_proc where pronamespace::regnamespace::text !~ '^(pg_|information_schema$)'
                union all
                select format('alter type %s owner to {Name}', oid::regtype) from pg_type
                where typnamespace::regnamespace::text !~ '^(pg_|information_schema$)' and (typtype in ('e', 'd', 'r') or typrelid in (select oid from pg_class where relkind = 'c'))
                union all
                select format('alter schema %s owner to {Name}', oid::regnamespace) from pg_namespace where nspname !~ '^(pg_|public$|information_schema$)'
            loop
                execute command;
            end loop;
        end $$
        """,
        app.ServerOf(database));

    /// <summary>Removes the login after the tenant databases that it owns or uses, because the server refuses it before.</summary>
    public async ValueTask DisposeAsync()
    {
        var used = await app.ExecuteAsync(
            $"""
            select datname from pg_database
            where datname <> current_database()
                and (datdba = '{Name}'::regrole or oid in (select dbid from pg_shdepend where refclassid = 'pg_authid'::regclass and refobjid = '{Name}'::regrole))
            """).ConfigureAwait(false);
        foreach (var database in used)
            await app.ExecuteAsync($"drop database \"{database}\" with (force)").ConfigureAwait(false);
        await app.ExecuteAsync($"drop owned by {Name}").ConfigureAwait(false);
        await app.ExecuteAsync($"drop role {Name}").ConfigureAwait(false);
    }
}
