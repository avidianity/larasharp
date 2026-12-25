select
    id, role, host, version, seen_revision, busy, state = 'stopping' as is_stopping,
    extract(epoch from now() - heartbeat_at)::float8 as silent_seconds
from framework.cell_instances
where cell_id is not distinct from cast(@cell_id as uuid)
order by started_at, id
