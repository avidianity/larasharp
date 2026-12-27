with ready as (
    select id from jobs
    where queue = @queue and reserved_at is null and available_at <= cast(unixepoch('subsec') * 1000 as integer)
    order by id limit 1
), expired as (
    -- codeint-ignore-next-line table-read-twice -- Ready and expired jobs use separate partial indexes before the oldest candidate wins.
    select id from jobs
    where queue = @queue and reserved_at is not null and reserved_at <= cast(unixepoch('subsec') * 1000 as integer) - @retry
    order by id limit 1
)
update jobs
set attempts = attempts + 1, reserved_at = cast(unixepoch('subsec') * 1000 as integer)
where id = (select id from ready union all select id from expired order by id limit 1)
returning id, queue, payload, attempts, strftime('%Y-%m-%dT%H:%M:%fZ', reserved_at / 1000.0, 'unixepoch');
