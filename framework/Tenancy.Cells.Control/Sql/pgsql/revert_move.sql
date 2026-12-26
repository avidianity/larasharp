with reverted as (
    update framework.tenant_moves
    set state = 'reverted', error = @error, finished_at = now()
    where id = @id and state in ('closing', 'copying')
    returning id
)

update framework.tenants as tenants
set move_id = null, updated_at = now()
from reverted
where tenants.move_id = reverted.id
