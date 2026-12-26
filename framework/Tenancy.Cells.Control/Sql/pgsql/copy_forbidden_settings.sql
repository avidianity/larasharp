-- codeint-ignore-file function-on-filter-column -- A name in the catalog can have another case, and the list is short.
select names.name
from unnest(cast(@names as text [])) as names (name)
left join pg_settings as known on lower(known.name) = lower(names.name)
where known.context is distinct from 'user'
    and not has_parameter_privilege(names.name, 'SET')
