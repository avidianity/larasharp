-- @prefix is the start of the queue name.
-- codeint-ignore-next-line function-on-filter-column -- Queue prefixes need literal case-sensitive matching, including wildcard characters. The queue column has no index.
delete from failed_jobs where failed_at < @before and substr(queue, 1, length(@prefix)) = @prefix;
