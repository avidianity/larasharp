delete from cache_entries where expires <= cast(unixepoch('subsec') * 1000 as integer);
