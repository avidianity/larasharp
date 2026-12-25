insert into framework.tenant_keys (key, tenant_id, purpose, created_at)
values (@key, @tenant_id, @purpose, @now)
on conflict (tenant_id, purpose) where expires_at is null do nothing;
