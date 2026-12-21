-- $1 cutoff
delete from framework.job_atomics where expires_at <= $1;
