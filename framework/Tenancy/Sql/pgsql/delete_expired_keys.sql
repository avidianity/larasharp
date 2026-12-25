delete from framework.tenant_keys
where tenant_id = @tenant_id and expires_at <= @now;
