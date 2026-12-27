update framework.jobs
set reserved_at = null, available_at = clock_timestamp() + @delay * interval '1 millisecond'
where id = @id and reserved_at = @reserved_at;
