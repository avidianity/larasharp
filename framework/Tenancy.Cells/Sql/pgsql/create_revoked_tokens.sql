-- +migrate Up
create schema if not exists framework;

create table framework.revoked_tokens (
    token_id text primary key,
    expires_at timestamptz not null
);
create index revoked_tokens_expires_at on framework.revoked_tokens (expires_at);

-- +migrate Down
-- codeint-ignore-next-line drop -- Rolling back removes only a table this migration added.
drop table if exists framework.revoked_tokens;
