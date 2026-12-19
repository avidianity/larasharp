-- $1 queue
select count(*) from framework.jobs where queue = $1;
