select
    format('pg_type %s', labels.enumtypid),
    'value',
    format('%L of %s', labels.enumlabel, labels.enumtypid::regtype),
    (rank() over (partition by labels.enumtypid order by labels.enumsortorder))::text
from pg_enum as labels
where labels.enumtypid >= 16384
union all
select
    format('pg_type %s', ranges.rngtypid),
    'definition of range',
    ranges.rngtypid::regtype::text,
    concat_ws(
        ' ', format_type(ranges.rngsubtype, null), nullif(ranges.rngcollation, 0)::regcollation, ranges.rngcanonical, ranges.rngsubdiff,
        classes.opcname, format_type(ranges.rngmultitypid, null)
    )
from pg_range as ranges
inner join pg_opclass as classes on classes.oid = ranges.rngsubopc
where ranges.rngtypid >= 16384
