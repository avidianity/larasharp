select
    format('pg_class %s', links.inhrelid),
    'parent',
    format('%s of %s', links.inhparent::regclass, links.inhrelid::regclass),
    links.inhseqno::text
from pg_inherits as links
where links.inhrelid >= 16384
