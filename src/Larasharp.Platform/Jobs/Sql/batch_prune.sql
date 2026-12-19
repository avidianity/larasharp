-- $1 cutoff
delete from framework.job_batches where finished_at < $1;
