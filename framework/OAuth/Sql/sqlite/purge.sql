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
where is_dynamic and revoked_at is null and last_used_at < @used_before
    -- codeint-ignore-next-line subquery-refers-to-outer-table -- The check stops at the first indexed row instead of reading the whole table.
    and not exists (select 1 from oauth_grants held where held.client_id = oauth_clients.id)
    -- codeint-ignore-next-line subquery-refers-to-outer-table -- The check stops at the first indexed row instead of reading the whole table.
    and not exists (select 1 from oauth_requests held where held.client_id = oauth_clients.id);

-- A metadata document URL identifies a client without a row, so its consents stay.
delete from oauth_consents
where client_id not like 'https://%'
    -- codeint-ignore-next-line subquery-refers-to-outer-table -- The check reads one row by primary key.
    and not exists (select 1 from oauth_clients known where known.id = oauth_consents.client_id);
