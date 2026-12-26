-- No application has this many migrations, so a longer list is wrong anyway.
select name, checksum
from only public.migrations
limit 100000
