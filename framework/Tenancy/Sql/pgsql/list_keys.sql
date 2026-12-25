select key, purpose, expires_at
from framework.tenant_keys
where tenant_id = @tenant_id and (expires_at is null or expires_at > @now)
order by purpose, expires_at is not null, expires_at desc;
