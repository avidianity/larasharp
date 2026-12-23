-- +migrate Up
create schema if not exists framework;
create table if not exists framework.jobs (
    id bigint generated always as identity primary key,
    queue text not null,
    payload jsonb not null,
    attempts integer not null default 0,
    reserved_at timestamptz,
    available_at timestamptz not null,
    created_at timestamptz not null
);
create index if not exists jobs_queue_available on framework.jobs (queue, available_at, id) where reserved_at is null;
create index if not exists jobs_queue_reserved on framework.jobs (queue, reserved_at, id) where reserved_at is not null;

create table if not exists framework.failed_jobs (
    id bigint generated always as identity primary key,
    uuid uuid not null unique,
    connection text not null,
    queue text not null,
    payload jsonb not null,
    exception text not null,
    failed_at timestamptz not null
);
create index if not exists failed_jobs_failed_at on framework.failed_jobs (failed_at);

create table if not exists framework.job_batches (
    id uuid primary key,
    name text not null,
    total_jobs integer not null,
    pending_jobs integer not null,
    failed_jobs integer not null,
    failed_job_ids jsonb not null,
    options jsonb not null,
    created_at timestamptz not null,
    cancelled_at timestamptz,
    finished_at timestamptz
);
create index if not exists job_batches_finished_at on framework.job_batches (finished_at);

create table if not exists framework.job_atomics (
    key text primary key,
    owner text,
    value bigint not null default 0,
    expires_at timestamptz not null
);
create index if not exists job_atomics_expires_at on framework.job_atomics (expires_at);

-- +migrate Down
-- The framework schema stays because the database cache store shares it.
-- codeint-ignore-next-line drop -- Rolling back removes only the queue tables this migration added.
drop table if exists framework.job_atomics, framework.job_batches, framework.failed_jobs, framework.jobs;
