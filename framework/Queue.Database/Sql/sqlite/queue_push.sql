insert into jobs (queue, payload, attempts, available_at, created_at)
values (@queue, @payload, @attempts, cast(unixepoch('subsec') * 1000 as integer) + @delay, cast(unixepoch('subsec') * 1000 as integer));
