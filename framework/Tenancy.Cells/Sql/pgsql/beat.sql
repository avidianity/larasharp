insert into framework.cell_instances (id, cell_id, role, host, version, seen_revision, busy, state)
values (@id, cast(@cell_id as uuid), @role, @host, @version, cast(@seen_revision as bigint), @busy, @state)
on conflict (id) do update
set seen_revision = excluded.seen_revision, busy = excluded.busy, state = excluded.state, heartbeat_at = now()
returning (select routing.revision from framework.cell_routing as routing where routing.id)
