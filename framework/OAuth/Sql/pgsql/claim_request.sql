update framework.oauth_requests
set user_id = @user_id
where id_hash = @id_hash and browser_hash = @browser_hash and expires_at > @now
    and (user_id is null or user_id = @user_id)
returning client_id, client_name, redirect_uri, scopes, state, challenge, resource, refreshable, expires_at;
