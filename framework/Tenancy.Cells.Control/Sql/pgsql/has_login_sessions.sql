select true
from pg_stat_activity as activity
where activity.datname = @database and activity.usename = @login
limit 1
