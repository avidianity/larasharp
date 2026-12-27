-- @id is null for all jobs. @prefix is the start of the queue name.
-- codeint-ignore-next-line function-on-filter-column -- Queue prefixes need literal case-sensitive matching, including wildcard characters. The queue column has no index.
delete from failed_jobs where (@id is null or uuid = @id) and substr(queue, 1, length(@prefix)) = @prefix;
