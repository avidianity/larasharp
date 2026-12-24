insert into framework.oauth_requests (id_hash, browser_hash, client_id, client_name, redirect_uri, scopes, state, challenge, resource, refreshable, expires_at)
values (@id_hash, @browser_hash, @client_id, @client_name, @redirect_uri, @scopes, @state, @challenge, @resource, @refreshable, @expires_at);
