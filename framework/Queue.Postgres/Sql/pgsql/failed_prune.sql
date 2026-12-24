-- $1 cutoff, $2 start of the queue name
delete from framework.failed_jobs where failed_at < $1 and queue ^@ $2;
