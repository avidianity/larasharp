-- codeint-ignore-file select-without-filter-or-limit -- A copy must find every one of them, and a database has few.
select format('the subscription "%s" would receive its changes twice; drop it', subscriptions.subname)
from pg_subscription as subscriptions
inner join pg_database as databases on databases.oid = subscriptions.subdbid
where databases.datname = current_database()
union all
select format('the publication "%s" has readers that do not follow the move; drop it', publications.pubname) from pg_publication as publications
union all
select format('the replication slot "%s" keeps the database in use; drop it', slots.slot_name)
from pg_replication_slots as slots
where slots.database = current_database()
union all
select format('the foreign server "%s" points to another system, and its logins cannot be copied; drop it', servers.srvname)
from pg_foreign_server as servers
union all
select format('the event trigger "%s" belongs to an administrator; drop it', triggers.evtname) from pg_event_trigger as triggers
union all
select format('%s has a security label', pg_describe_object(labels.classoid, labels.objoid, labels.objsubid)) from pg_seclabel as labels
