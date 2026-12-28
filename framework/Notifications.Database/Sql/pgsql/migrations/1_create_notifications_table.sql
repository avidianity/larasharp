-- +migrate Up
create schema if not exists framework;
create table if not exists framework.notifications (
    id text primary key,
    recipient_type text not null,
    recipient_id text not null,
    type text not null,
    data jsonb not null,
    created_at timestamptz not null,
    read_at timestamptz
);
create index if not exists notifications_recipient_created
    on framework.notifications (recipient_type, recipient_id, created_at desc, id desc);
create index if not exists notifications_recipient_unread
    on framework.notifications (recipient_type, recipient_id, created_at desc, id desc)
    where read_at is null;

-- +migrate Down
-- codeint-ignore-next-line drop -- Rollback removes only the table created by this migration.
drop table if exists framework.notifications;
