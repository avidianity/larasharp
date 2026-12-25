update framework.tenant_keys
set expires_at = @expires_at
where tenant_id = @tenant_id and purpose = @purpose and expires_at is null;
