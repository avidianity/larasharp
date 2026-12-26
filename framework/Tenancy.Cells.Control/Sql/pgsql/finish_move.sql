with finished as (
    update framework.tenant_moves
    set state = 'done', finished_at = now()
    where id = @id and state = 'switched'
    returning id
)

update framework.tenants as tenants
set move_id = null, updated_at = now()
from finished
where tenants.move_id = finished.id
