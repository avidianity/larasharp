-- codeint-ignore-file select-without-filter-or-limit -- The check looks at every job.
-- codeint-ignore-file function-on-filter-column -- An operator runs the check by hand, and the tables of jobs are small.
-- The queues of a cell start with its name. A move renames the queues of its tenant, so a tenant that moves is left out.
with jobs as (
    select 'queued' as kind, queue, payload ->> 'isolation' as tenant
    from framework.jobs
    union all
    select 'failed' as kind, queue, payload ->> 'isolation' as tenant
    from framework.failed_jobs
)
select lost.kind, lost.queue, lost.tenant is not null, tenants.code, count(*)
from jobs as lost
left join framework.tenants as tenants on tenants.id::text = lost.tenant
left join framework.cells as readers on readers.name = split_part(lost.queue, ':', 1) and readers.status <> 'retired'
where tenants.move_id is null
    and (readers.id is null or (lost.tenant is not null and readers.id is distinct from tenants.cell_id))
group by lost.kind, lost.queue, lost.tenant is not null, tenants.code
order by lost.queue, tenants.code, lost.kind
