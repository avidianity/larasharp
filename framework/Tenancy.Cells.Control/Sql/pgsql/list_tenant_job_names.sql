-- codeint-ignore-file select-without-filter-or-limit -- The first part of each query has only the jobs of one tenant.
with recursive steps as (
    (
        select payload
        from framework.jobs
        where payload ->> 'isolation' = @tenant
        union all
        select payload
        from framework.failed_jobs
        where payload ->> 'isolation' = @tenant
    )
    union all
    -- A chain has the jobs that come later, and the one for its failure.
    select jsonb_path_query(payload, '$.keyvalue() ? (@.key == "chain" || @.key == "chainCatch").value[*] ? (@.type() == "object")') as payload
    from steps
)

select coalesce(payload ->> 'job', '') as job
from steps
group by job
order by job
