-- The last finished move comes first. An operation has at most one move that did not go back.
select
    moves.id, moves.tenant_id, tenants.code, moves.source_cell_id, moves.target_cell_id, moves.source_database, moves.target_database,
    moves.source_server, moves.target_server, moves.state, moves.is_back, moves.switched_at, moves.finished_at,
    coalesce(moves.finished_at <= now() - interval '7 days', false) as is_old,
    moves.source_database = tenants.database_name as is_source_in_use
from framework.tenant_moves as moves
inner join framework.tenants as tenants on tenants.id = moves.tenant_id
where (moves.operation_id = @operation and moves.state <> 'reverted') or (tenants.code = @finished_of and moves.state = 'done')
order by moves.switched_at desc nulls first, moves.id desc
