-- +migrate Up
create table if not exists notifications (
    id text primary key,
    recipient_type text not null,
    recipient_id text not null,
    type text not null,
    data text not null,
    created_at text not null,
    read_at text
);
create index if not exists notifications_recipient_created
    on notifications (recipient_type, recipient_id, created_at desc, id desc);
create index if not exists notifications_recipient_unread
    on notifications (recipient_type, recipient_id, created_at desc, id desc)
    where read_at is null;

-- +migrate Down
-- codeint-ignore-next-line drop -- Rollback removes only the table created by this migration.
drop table if exists notifications;
