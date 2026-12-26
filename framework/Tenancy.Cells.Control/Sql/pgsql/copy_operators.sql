-- PostgreSQL prints no definition for these objects, so the parts that matter are compared. A cast and a transform have no owner.
select format('pg_operator %s', oid), pg_get_userbyid(oprowner)::text, concat_ws(' ', oprcode, oprrest, oprjoin, oprcanmerge, oprcanhash)
from pg_operator
where oid >= 16384
union all
select format('pg_opclass %s', oid), pg_get_userbyid(opcowner)::text, concat_ws(' ', opcdefault, opcintype::regtype)
from pg_opclass
where oid >= 16384
union all
select format('pg_opfamily %s', oid), pg_get_userbyid(opfowner)::text, ''
from pg_opfamily
where oid >= 16384
union all
select format('pg_conversion %s', oid), pg_get_userbyid(conowner)::text, concat_ws(' ', conforencoding, contoencoding, conproc, condefault)
from pg_conversion
where oid >= 16384
union all
select format('pg_cast %s', oid), '', concat_ws(' ', nullif(castfunc, 0)::regprocedure, castcontext, castmethod)
from pg_cast
where oid >= 16384
union all
select format('pg_transform %s', oid), '', ''
from pg_transform
where oid >= 16384
