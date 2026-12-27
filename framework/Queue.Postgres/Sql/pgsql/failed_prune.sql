-- @prefix is the start of the queue name.
delete from framework.failed_jobs where failed_at < @before and queue ^@ @prefix;
