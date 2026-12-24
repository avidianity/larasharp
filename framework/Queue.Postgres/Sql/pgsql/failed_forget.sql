-- $1 uuid, or null for all, $2 start of the queue name
delete from framework.failed_jobs where ($1::uuid is null or uuid = $1) and queue ^@ $2;
