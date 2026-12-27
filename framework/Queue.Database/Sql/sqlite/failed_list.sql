-- @id is null for all jobs. @prefix is the start of the queue name.
select uuid, connection, queue, payload, exception, failed_at
from failed_jobs
-- codeint-ignore-next-line function-on-filter-column -- Queue prefixes need literal case-sensitive matching, including wildcard characters. The queue column has no index.
where (@id is null or uuid = @id) and substr(queue, 1, length(@prefix)) = @prefix
order by id;
