-- $1 cutoff
delete from framework.failed_jobs where failed_at < $1;
