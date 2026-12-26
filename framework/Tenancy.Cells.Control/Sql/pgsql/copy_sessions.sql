-- A process of the server itself, such as autovacuum, has no user.
select activity.pid, activity.usename::text
from pg_stat_activity as activity
where activity.datname = @name
    and activity.usesysid is not null
    and activity.pid <> all(cast(@own as integer []))
