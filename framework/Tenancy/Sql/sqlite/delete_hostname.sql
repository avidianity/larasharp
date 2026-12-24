delete from tenant_hostnames
where tenant_id = @tenant_id and hostname = @hostname;
