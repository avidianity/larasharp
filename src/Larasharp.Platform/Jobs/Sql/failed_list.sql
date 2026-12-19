-- $1 uuid, or null for all
select uuid, connection, queue, payload::text, exception, failed_at
from framework.failed_jobs
where $1::uuid is null or uuid = $1
order by id;
