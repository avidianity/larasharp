insert into framework.oauth_consents (user_id, client_id, resource, scope, granted_at)
values (@user_id, @client_id, @resource, @scope, @granted_at)
on conflict do nothing;
