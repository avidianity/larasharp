-- codeint-ignore-file function-on-filter-column -- The catalog has few rows, and the function gives the answer that PostgreSQL itself uses.
select format('the index %s is not valid; build it again or drop it', indexes.indexrelid::regclass)
from pg_index as indexes
where not indexes.indisvalid
union all
select format(
    'the collation %s has another version than when it was made, so its indexes can be wrong; build them again, and run: alter collation %s refresh version;',
    collations.oid::regcollation, collations.oid::regcollation
)
from pg_collation as collations
where collations.oid >= 16384 and collations.collversion is distinct from pg_collation_actual_version(collations.oid)
