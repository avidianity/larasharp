delete from failed_jobs
where uuid = @id
  and connection = @connection
  and queue = @queue
  and payload = @payload
  and exception = @exception
  and failed_at = @failed_at;
