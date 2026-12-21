-- $1 queue, $2 now, $3 expired reservation cutoff
with next as (
    select id
    from framework.jobs
    where queue = $1
      and ((reserved_at is null and available_at <= $2)
           or (reserved_at is not null and reserved_at <= $3))
    order by id
    limit 1
    for update skip locked
)
-- codeint-ignore-next-line table-read-twice -- PostgreSQL cannot combine UPDATE with ORDER BY ... LIMIT 1 FOR UPDATE SKIP LOCKED without referencing framework.jobs twice.
update framework.jobs
set attempts = attempts + 1,
    reserved_at = $2
from next
where framework.jobs.id = next.id
returning framework.jobs.id, framework.jobs.queue, framework.jobs.payload::text, framework.jobs.attempts, framework.jobs.reserved_at;
