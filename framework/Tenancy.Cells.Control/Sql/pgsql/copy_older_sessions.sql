select activity.pid, activity.usename::text
from pg_stat_activity as activity
where activity.application_name = @application
    and activity.pid <> all(cast(@own as integer []))
