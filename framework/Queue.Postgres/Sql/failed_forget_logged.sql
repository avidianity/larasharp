-- $1 uuid, $2 connection, $3 queue, $4 payload, $5 exception, $6 failed at
delete from framework.failed_jobs
where uuid = $1
  and connection = $2
  and queue = $3
  and payload = $4::jsonb
  and exception = $5
  and failed_at = $6;
