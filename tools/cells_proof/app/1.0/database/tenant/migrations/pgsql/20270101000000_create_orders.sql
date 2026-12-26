-- +migrate Up
create table orders (
    id bigint generated always as identity primary key,
    number bigint not null,
    cell text not null,
    created_at timestamptz not null default clock_timestamp(),
    processed_at timestamptz
);
create trigger capture after insert or update or delete on orders
    for each row execute function history.capture();

-- +migrate Down
-- codeint-ignore-next-line drop -- Rolling back removes only the table that this migration added.
drop table orders;
