with uses as (
    select 'tenant' as kind from framework.tenants where cell_id = @id
    union all
    select 'move' from framework.tenant_moves
    where @id in (source_cell_id, target_cell_id) and state in ('closing', 'copying', 'switched')
    union all
    select 'job' from framework.jobs where queue ^@ (@name || ':')
    union all
    select 'failed job' from framework.failed_jobs where queue ^@ (@name || ':')
)
-- codeint-ignore-next-line select-without-filter-or-limit -- Each part above has its own filter.
select
    count(*) filter (where kind = 'tenant') as tenants, count(*) filter (where kind = 'move') as moves,
    count(*) filter (where kind = 'job') as jobs, count(*) filter (where kind = 'failed job') as failed_jobs
from uses
