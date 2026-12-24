insert into framework.oauth_clients (id, name, secret_hash, redirect_uris, grant_types, scopes, first_party, is_dynamic, created_at)
values (@id, @name, @secret_hash, @redirect_uris, @grant_types, @scopes, @first_party, @is_dynamic, @created_at);
