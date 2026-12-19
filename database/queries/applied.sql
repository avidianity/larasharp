select name, checksum, batch from public.migrations order by name collate "C" limit @count;
