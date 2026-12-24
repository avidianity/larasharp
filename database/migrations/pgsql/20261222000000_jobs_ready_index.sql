-- +migrate NoTransaction
-- +migrate Up
create index concurrently if not exists jobs_queue_ready on framework.jobs (queue, id) where reserved_at is null;

-- +migrate Down
-- codeint-ignore-next-line drop -- Rolling back removes only the index this migration added; no data is lost.
drop index if exists framework.jobs_queue_ready;
