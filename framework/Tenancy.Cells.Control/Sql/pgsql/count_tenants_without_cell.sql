select count(*)
from framework.tenants
where cell_id is null and status <> 'closed'
