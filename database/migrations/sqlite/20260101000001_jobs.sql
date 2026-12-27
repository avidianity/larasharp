-- +migrate Up
create table if not exists jobs (
    id integer primary key autoincrement,
    queue text not null,
    payload text not null,
    attempts integer not null default 0,
    reserved_at integer,
    available_at integer not null,
    created_at integer not null
);
create index if not exists jobs_queue_available on jobs (queue, available_at, id) where reserved_at is null;
create index if not exists jobs_queue_reserved on jobs (queue, reserved_at, id) where reserved_at is not null;

create table if not exists failed_jobs (
    id integer primary key autoincrement,
    uuid text not null unique,
    connection text not null,
    queue text not null,
    payload text not null,
    exception text not null,
    failed_at text not null
);
create index if not exists failed_jobs_failed_at on failed_jobs (failed_at);

create table if not exists job_batches (
    id text primary key,
    name text not null,
    total_jobs integer not null,
    pending_jobs integer not null,
    failed_jobs integer not null,
    failed_job_ids text not null,
    options text not null,
    created_at text not null,
    cancelled_at text,
    finished_at text
);
create index if not exists job_batches_finished_at on job_batches (finished_at);

create table if not exists job_atomics (
    key text primary key,
    owner text,
    value integer not null default 0,
    expires_at integer not null
);
create index if not exists job_atomics_expires_at on job_atomics (expires_at);

-- +migrate Down
-- codeint-ignore-next-line drop -- Rollback removes only the table created by this migration.
drop table if exists job_atomics;
-- codeint-ignore-next-line drop -- Rollback removes only the table created by this migration.
drop table if exists job_batches;
-- codeint-ignore-next-line drop -- Rollback removes only the table created by this migration.
drop table if exists failed_jobs;
-- codeint-ignore-next-line drop -- Rollback removes only the table created by this migration.
drop table if exists jobs;
