delete from framework.cache_entries where expires <= floor(extract(epoch from statement_timestamp()) * 1000)::bigint;
