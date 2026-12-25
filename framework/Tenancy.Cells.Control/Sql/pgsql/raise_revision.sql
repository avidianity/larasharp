update framework.cell_routing
set revision = gen_random_uuid()
where id
returning revision
