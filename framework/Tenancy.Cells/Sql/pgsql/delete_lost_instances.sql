delete from framework.cell_instances
where cell_id is not distinct from cast(@cell_id as uuid) and heartbeat_at < now() - interval '1 day'
