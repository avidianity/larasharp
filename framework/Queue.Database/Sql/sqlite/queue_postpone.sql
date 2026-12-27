-- The reservation counted an attempt that never ran, so this takes it back.
update jobs
set reserved_at = null, available_at = cast(unixepoch('subsec') * 1000 as integer) + @delay, attempts = attempts - 1
where id = @id and reserved_at = round(unixepoch(@reserved_at, 'subsec') * 1000);
