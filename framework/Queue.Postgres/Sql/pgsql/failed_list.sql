-- $1 uuid, or null for all, $2 start of the queue name
select uuid, connection, queue, payload::text, exception, failed_at
from framework.failed_jobs
where ($1::uuid is null or uuid = $1) and queue ^@ $2
order by id;
