-- +migrate Up
create table oauth_clients (
    id text primary key,
    name text not null,
    secret_hash text,
    redirect_uris text not null,
    grant_types text not null,
    scopes text,
    first_party integer not null,
    is_dynamic integer not null,
    created_at text not null,
    last_used_at text not null,
    revoked_at text
);

create table oauth_requests (
    id_hash text primary key,
    browser_hash text not null,
    user_id text,
    client_id text not null,
    client_name text not null,
    redirect_uri text not null,
    scopes text not null,
    state text,
    challenge text not null,
    resource text not null,
    refreshable integer not null,
    expires_at text not null
);
create index oauth_requests_client_id on oauth_requests (client_id);
create index oauth_requests_expires_at on oauth_requests (expires_at);

create table oauth_grants (
    id text primary key,
    client_id text not null,
    user_id text,
    scopes text not null,
    resource text not null,
    refreshable integer not null,
    created_at text not null,
    expires_at text not null,
    revoked_at text
);
create index oauth_grants_client_id on oauth_grants (client_id);
create index oauth_grants_user_id on oauth_grants (user_id);
create index oauth_grants_expires_at on oauth_grants (expires_at);

create table oauth_codes (
    hash text primary key,
    grant_id text not null references oauth_grants (id) on delete cascade,
    redirect_uri text not null,
    challenge text not null,
    expires_at text not null,
    used_at text
);
create index oauth_codes_grant_id on oauth_codes (grant_id);

create table oauth_refresh_tokens (
    hash text primary key,
    grant_id text not null references oauth_grants (id) on delete cascade,
    expires_at text not null,
    used_at text
);
create index oauth_refresh_tokens_grant_id on oauth_refresh_tokens (grant_id);
create index oauth_refresh_tokens_expires_at on oauth_refresh_tokens (expires_at);

create table oauth_consents (
    user_id text not null,
    client_id text not null,
    resource text not null,
    scope text not null,
    granted_at text not null,
    primary key (user_id, client_id, resource, scope)
);
create index oauth_consents_client_id on oauth_consents (client_id);

-- +migrate Down
-- codeint-ignore-next-line drop -- Rolling back removes only a table this migration added.
drop table if exists oauth_consents;
-- codeint-ignore-next-line drop -- Rolling back removes only a table this migration added.
drop table if exists oauth_refresh_tokens;
-- codeint-ignore-next-line drop -- Rolling back removes only a table this migration added.
drop table if exists oauth_codes;
-- codeint-ignore-next-line drop -- Rolling back removes only a table this migration added.
drop table if exists oauth_grants;
-- codeint-ignore-next-line drop -- Rolling back removes only a table this migration added.
drop table if exists oauth_requests;
-- codeint-ignore-next-line drop -- Rolling back removes only a table this migration added.
drop table if exists oauth_clients;
