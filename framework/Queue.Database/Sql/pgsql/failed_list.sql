-- @id is null for all jobs. @prefix is the start of the queue name.
select uuid, connection, queue, payload::text, exception, failed_at
from framework.failed_jobs
where (@id::uuid is null or uuid = @id) and queue ^@ @prefix
order by id;
