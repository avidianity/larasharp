select set_config('lock_timeout', '5s', true);
-- A foreign key does not wait for the update below, so a tenant could come between its check and its change.
select id from framework.cells where id = @id for update;
update framework.cells
set status = 'retired', updated_at = now()
where
    id = @id and status = @status
    and not exists (
        select from framework.tenants where tenants.cell_id = @id
        union all
        select from framework.tenant_moves
        where @id in (tenant_moves.source_cell_id, tenant_moves.target_cell_id) and tenant_moves.state in ('closing', 'copying', 'switched')
        union all
        select from framework.jobs where jobs.queue ^@ (@name || ':')
        union all
        select from framework.failed_jobs where failed_jobs.queue ^@ (@name || ':')
    )
