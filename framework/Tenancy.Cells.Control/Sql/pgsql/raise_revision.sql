update framework.cell_routing
set revision = revision + 1
where id
returning revision
