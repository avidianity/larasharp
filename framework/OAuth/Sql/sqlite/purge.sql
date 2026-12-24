delete from oauth_requests
where expires_at < @expired_before;

delete from oauth_refresh_tokens
where expires_at < @expired_before
    or grant_id in (select id from oauth_grants where expires_at < @expired_before);

delete from oauth_codes
where grant_id in (select id from oauth_grants where expires_at < @expired_before);

delete from oauth_grants
where expires_at < @expired_before;

delete from oauth_clients
where is_dynamic and revoked_at is null and created_at < @created_before
    -- codeint-ignore-next-line subquery-refers-to-outer-table -- The check stops at the first indexed row instead of reading the whole table.
    and not exists (select 1 from oauth_grants held where held.client_id = oauth_clients.id)
    -- codeint-ignore-next-line subquery-refers-to-outer-table -- The check stops at the first indexed row instead of reading the whole table.
    and not exists (select 1 from oauth_consents held where held.client_id = oauth_clients.id);
