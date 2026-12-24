-- $1 uuid, or null for all
delete from framework.failed_jobs where $1::uuid is null or uuid = $1;
