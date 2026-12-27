-- +migrate Up
create schema if not exists framework;

create table framework.oauth_clients (
    id text primary key,
    name text not null,
    secret_hash text,
    redirect_uris text not null,
    grant_types text not null,
    scopes text,
    first_party boolean not null,
    is_dynamic boolean not null,
    created_at timestamptz not null,
    last_used_at timestamptz not null,
    revoked_at timestamptz
);

create table framework.oauth_requests (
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
    refreshable boolean not null,
    expires_at timestamptz not null
);
create index oauth_requests_client_id on framework.oauth_requests (client_id);
create index oauth_requests_expires_at on framework.oauth_requests (expires_at);

create table framework.oauth_grants (
    id text primary key,
    client_id text not null,
    user_id text,
    scopes text not null,
    resource text not null,
    refreshable boolean not null,
    created_at timestamptz not null,
    expires_at timestamptz not null,
    revoked_at timestamptz
);
create index oauth_grants_client_id on framework.oauth_grants (client_id);
create index oauth_grants_user_id on framework.oauth_grants (user_id);
create index oauth_grants_expires_at on framework.oauth_grants (expires_at);

create table framework.oauth_codes (
    hash text primary key,
    grant_id text not null references framework.oauth_grants (id) on delete cascade,
    redirect_uri text not null,
    challenge text not null,
    expires_at timestamptz not null,
    used_at timestamptz
);
create index oauth_codes_grant_id on framework.oauth_codes (grant_id);

create table framework.oauth_refresh_tokens (
    hash text primary key,
    grant_id text not null references framework.oauth_grants (id) on delete cascade,
    expires_at timestamptz not null,
    used_at timestamptz
);
create index oauth_refresh_tokens_grant_id on framework.oauth_refresh_tokens (grant_id);
create index oauth_refresh_tokens_expires_at on framework.oauth_refresh_tokens (expires_at);

create table framework.oauth_consents (
    user_id text not null,
    client_id text not null,
    resource text not null,
    scope text not null,
    granted_at timestamptz not null,
    primary key (user_id, client_id, resource, scope)
);
create index oauth_consents_client_id on framework.oauth_consents (client_id);

-- +migrate Down
-- The framework schema stays because other framework tables share it.
-- codeint-ignore-next-line drop -- Rolling back removes only the tables this migration added.
drop table if exists framework.oauth_consents,
    framework.oauth_refresh_tokens,
    framework.oauth_codes,
    framework.oauth_grants,
    framework.oauth_requests,
    framework.oauth_clients;
