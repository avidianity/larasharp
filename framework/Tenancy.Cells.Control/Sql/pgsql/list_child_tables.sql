select child.inhparent::bigint, child.inhrelid::bigint
from pg_inherits child
where not child.inhdetachpending
