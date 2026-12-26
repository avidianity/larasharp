select
    format('pg_proc %s', routines.oid),
    pg_get_userbyid(routines.proowner)::text,
    jsonb_build_object(
        'returns', pg_get_function_result(routines.oid),
        'arguments', pg_get_function_identity_arguments(routines.oid),
        'aggregate', to_jsonb(aggregates) - array['aggfnoid', 'aggtranstype', 'aggmtranstype', 'aggsortop'],
        'state', format_type(aggregates.aggtranstype, null),
        'moving state', nullif(aggregates.aggmtranstype, 0)::regtype::text,
        'sort operator', nullif(aggregates.aggsortop, 0)::regoperator::text,
        'parallel', routines.proparallel
    )::text
from pg_proc as routines
left join pg_aggregate as aggregates on aggregates.aggfnoid = routines.oid
where routines.oid >= 16384
