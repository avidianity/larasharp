select case
    when to_regclass('framework.cache_entries') is null then 'framework.cache_entries'
    when to_regclass('framework.cache_locks') is null then 'framework.cache_locks'
end;
