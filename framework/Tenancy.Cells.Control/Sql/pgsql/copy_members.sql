-- The objects that belong to an extension, and the functions of a range type, which belong to the administrator who made the server.
select format('%s %s', links.classid::regclass, links.objid)
from pg_depend as links
where links.deptype = 'e' or (links.deptype = 'i' and links.classid = 'pg_proc'::regclass)
