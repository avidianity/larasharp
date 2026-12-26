-- The sessions of a login in all databases.
select activity.pid, activity.usename::text
from pg_stat_activity as activity
where activity.usename = @login
    and activity.pid <> all(cast(@own as integer []))
