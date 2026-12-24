update framework.tenant_owner
set seeded_at = @now
where tenant_id = @tenant_id;
