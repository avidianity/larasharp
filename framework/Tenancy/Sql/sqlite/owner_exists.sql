select exists (select 1 from sqlite_master where type = 'table' and name = 'larasharp_tenant_owner');
