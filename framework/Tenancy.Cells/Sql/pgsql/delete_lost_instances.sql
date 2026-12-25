delete from framework.cell_instances
where cell_id = @cell_id and heartbeat_at < now() - interval '1 day'
