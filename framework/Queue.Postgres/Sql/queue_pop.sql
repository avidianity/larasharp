-- $1 queue, $2 now, $3 expired reservation cutoff
-- Each branch walks its own partial index in id order, so the ready branch never scans past in-flight reservations.
with ready as (
    select id
    from framework.jobs
    where queue = $1 and reserved_at is null and available_at <= $2
    order by id
    limit 1
    for update skip locked
), expired as (
    select id
    -- codeint-ignore-next-line table-read-twice -- PostgreSQL rejects FOR UPDATE inside UNION and cannot combine UPDATE with ORDER BY ... LIMIT 1 FOR UPDATE SKIP LOCKED, so each partial index branch locks in its own CTE.
    from framework.jobs
    where queue = $1 and reserved_at is not null and reserved_at <= $3
    order by id
    limit 1
    for update skip locked
), next as (
    select id from ready
    union all
    select id from expired
    order by id
    limit 1
)
update framework.jobs
set attempts = attempts + 1,
    reserved_at = $2
from next
where framework.jobs.id = next.id
returning framework.jobs.id, framework.jobs.queue, framework.jobs.payload::text, framework.jobs.attempts, framework.jobs.reserved_at;
