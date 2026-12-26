-- A cell can write here what it wants, so the names and their number have a limit.
select left(name, 300), left(checksum, 100), batch
from only public.migrations
order by name collate pg_catalog."C"
limit 10000
