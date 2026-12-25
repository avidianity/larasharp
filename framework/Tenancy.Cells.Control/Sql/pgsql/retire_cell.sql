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
