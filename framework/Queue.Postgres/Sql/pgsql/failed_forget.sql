-- @id is null for all jobs. @prefix is the start of the queue name.
delete from framework.failed_jobs where (@id::uuid is null or uuid = @id) and queue ^@ @prefix;
