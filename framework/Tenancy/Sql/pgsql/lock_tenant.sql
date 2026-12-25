select 1
from framework.tenants
where id = @id
for update;
