-- codeint-ignore-file count-without-filter -- The lists are the changed jobs of one tenant.
-- codeint-ignore-file select-without-filter-or-limit -- The lists are the changed jobs of one tenant.
-- codeint-ignore-file subquery-in-select-list -- The lists are the changed jobs of one tenant.
-- The lock on the tenant makes a move wait, which renames these jobs itself. No row comes back when the tenant moves already.
with owner as (
    select tenants.id::text as tenant, cells.name || ':' as start
    from framework.tenants as tenants
    inner join framework.cells as cells on cells.id = tenants.cell_id
    where tenants.id = @tenant and tenants.move_id is null
    for share of tenants
),

waiting as (
    update framework.jobs as jobs
    set queue = owner.start || regexp_replace(jobs.queue, '^[^:]*:', '')
    from owner
    where jobs.payload ->> 'isolation' = owner.tenant and not jobs.queue ^@ owner.start
    returning 1
),

failed as (
    update framework.failed_jobs as jobs
    set queue = owner.start || regexp_replace(jobs.queue, '^[^:]*:', '')
    from owner
    where jobs.payload ->> 'isolation' = owner.tenant and not jobs.queue ^@ owner.start
    returning 1
)

select rtrim(owner.start, ':'), (select count(*) from waiting), (select count(*) from failed)
from owner
