-- A finished move leaves the source, and a reverted one can leave the target.
select
    tenants.code,
    case moves.state when 'done' then moves.source_server else moves.target_server end as server,
    case moves.state when 'done' then moves.source_database else moves.target_database end as database
from framework.tenant_moves as moves
inner join framework.tenants as tenants on tenants.id = moves.tenant_id
where moves.state in ('done', 'reverted')
order by tenants.code, moves.id
