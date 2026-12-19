-- $1 key
delete from framework.job_atomics where key = $1;
