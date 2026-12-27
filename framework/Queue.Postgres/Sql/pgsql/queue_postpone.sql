-- The reservation counted an attempt that never ran, so this takes it back.
update framework.jobs
set reserved_at = null, available_at = @available_at, attempts = attempts - 1
where id = @id and reserved_at = @reserved_at;
