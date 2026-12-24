update tenants
set status = @status, updated_at = @now
where id = @id and status = @expected;
