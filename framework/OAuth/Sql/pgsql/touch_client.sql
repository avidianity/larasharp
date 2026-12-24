update framework.oauth_clients
set last_used_at = @now
where id = @id and is_dynamic and last_used_at < @stale_before;
