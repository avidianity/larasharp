delete from framework.tenant_keys
where tenant_id = @tenant_id and key = @key;
