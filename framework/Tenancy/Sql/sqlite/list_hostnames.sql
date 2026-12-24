select hostname
from tenant_hostnames
where tenant_id = @tenant_id
order by created_at, hostname;
