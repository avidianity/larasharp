-- +migrate Up
alter table orders add column receipt_sent_at timestamptz;

-- +migrate Down
alter table orders drop column receipt_sent_at;
