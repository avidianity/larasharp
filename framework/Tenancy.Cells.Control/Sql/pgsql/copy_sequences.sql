select
    format('pg_class %s', sequences.seqrelid),
    'definition of sequence',
    sequences.seqrelid::regclass::text,
    concat_ws(
        ' ', format_type(sequences.seqtypid, null), sequences.seqstart, sequences.seqincrement, sequences.seqmin,
        sequences.seqmax, sequences.seqcache, sequences.seqcycle, pg_describe_object(links.refclassid, links.refobjid, links.refobjsubid)
    )
from pg_sequence as sequences
left join pg_depend as links
    on links.classid = 'pg_class'::regclass and links.objid = sequences.seqrelid and links.deptype in ('a', 'i')
where sequences.seqrelid >= 16384
