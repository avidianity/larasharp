-- $1 queue
delete from framework.jobs where queue = $1;
