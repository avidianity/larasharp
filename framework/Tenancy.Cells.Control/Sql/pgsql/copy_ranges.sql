select
    format('pg_type %s', ranges.rngtypid),
    'definition of range',
    ranges.rngtypid::regtype::text,
    '',
    concat_ws(
        ' ', format_type(ranges.rngsubtype, null), nullif(ranges.rngcollation, 0)::regcollation, ranges.rngcanonical, ranges.rngsubdiff,
        classes.opcname, format_type(ranges.rngmultitypid, null)
    )
from pg_range as ranges
inner join pg_opclass as classes on classes.oid = ranges.rngsubopc
where ranges.rngtypid >= 16384
