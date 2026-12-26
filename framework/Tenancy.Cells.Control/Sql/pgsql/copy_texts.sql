-- PostgreSQL prints no definition for most of these objects, so the parts that matter are compared.
select
    format('pg_collation %s', oid),
    pg_get_userbyid(collowner)::text,
    concat_ws('|', collprovider, collisdeterministic, collcollate, collctype, colllocale, collicurules)
from pg_collation
where oid >= 16384
union all
select format('pg_ts_dict %s', oid), pg_get_userbyid(dictowner)::text, coalesce(dictinitoption, '')
from pg_ts_dict
where oid >= 16384
union all
select format('pg_ts_config %s', oid), pg_get_userbyid(cfgowner)::text, ''
from pg_ts_config
where oid >= 16384
union all
select format('pg_statistic_ext %s', oid), pg_get_userbyid(stxowner)::text, coalesce(stxstattarget::text, '')
from pg_statistic_ext
where oid >= 16384
