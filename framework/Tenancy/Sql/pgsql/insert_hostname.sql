insert into framework.tenant_hostnames (hostname, tenant_id, created_at)
values (@hostname, @tenant_id, @now)
on conflict (hostname) do nothing;
