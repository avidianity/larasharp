update framework.jobs
set reserved_at = null, available_at = @available_at
where id = @id and reserved_at = @reserved_at;
