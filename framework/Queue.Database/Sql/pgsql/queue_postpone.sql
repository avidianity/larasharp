-- The reservation counted an attempt that never ran, so this takes it back.
update framework.jobs
set reserved_at = null, available_at = clock_timestamp() + @delay * interval '1 millisecond', attempts = attempts - 1
where id = @id and reserved_at = @reserved_at;
