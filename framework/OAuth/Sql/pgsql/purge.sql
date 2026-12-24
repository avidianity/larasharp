delete from framework.oauth_requests
where expires_at < @expired_before;

delete from framework.oauth_refresh_tokens
where expires_at < @expired_before
    or grant_id in (select id from framework.oauth_grants where expires_at < @expired_before);

delete from framework.oauth_codes
where grant_id in (select id from framework.oauth_grants where expires_at < @expired_before);

delete from framework.oauth_grants
where expires_at < @expired_before;

delete from framework.oauth_clients
where is_dynamic and revoked_at is null and created_at < @created_before
    -- codeint-ignore-next-line subquery-refers-to-outer-table -- The check stops at the first indexed row instead of reading the whole table.
    and not exists (select 1 from framework.oauth_grants held where held.client_id = framework.oauth_clients.id)
    -- codeint-ignore-next-line subquery-refers-to-outer-table -- The check stops at the first indexed row instead of reading the whole table.
    and not exists (select 1 from framework.oauth_consents held where held.client_id = framework.oauth_clients.id);
