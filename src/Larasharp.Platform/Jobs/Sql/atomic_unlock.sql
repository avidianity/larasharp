-- $1 key, $2 owner
delete from framework.job_atomics where key = $1 and owner = $2;
