select set_config('larasharp.login', @login, true);
do $$
declare
    login text := current_setting('larasharp.login');
    rights text;
begin
    if not has_database_privilege(login, current_database(), 'connect') then
        execute format('grant connect on database %I to %I', current_database(), login);
    end if;
    foreach rights in array array[
        'usage on schema framework',
        'select, insert, update, delete on framework.jobs, framework.failed_jobs, framework.job_batches, framework.job_atomics, framework.revoked_tokens',
        'select on framework.cells, framework.cell_routing, framework.tenant_moves, framework.tenants',
        'update (status, updated_at) on framework.tenants',
        'select, insert, delete on framework.tenant_hostnames',
        'select, insert, update (expires_at), delete on framework.tenant_keys',
        'select, insert, update, delete on framework.cell_instances, framework.tenant_missed_tasks'
    ]
    loop
        execute format('grant %s to %I', rights, login);
    end loop;
end $$
