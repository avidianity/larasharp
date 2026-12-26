-- The computers write the time of a job, and their clocks can differ. The tenant had no work between its close and its switch, so the middle of this time parts old and new jobs best.
with finished as (
    select closed_at + (switched_at - closed_at) / 2 as middle
    from framework.tenant_moves
    where id = @finished
),

made as (
    delete from framework.jobs as jobs
    using finished
    where jobs.payload ->> 'isolation' = @tenant and jobs.queue ^@ @source and jobs.created_at > finished.middle
    returning jobs.queue, jobs.payload
)

insert into framework.failed_jobs (uuid, connection, queue, payload, exception, failed_at)
-- codeint-ignore-next-line select-without-filter-or-limit -- The part above has its own filter.
select cast(payload ->> 'id' as uuid), 'database', queue, payload, @reason, now()
from made
on conflict (uuid) do nothing
