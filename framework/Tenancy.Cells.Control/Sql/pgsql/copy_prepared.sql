select prepared.gid from pg_prepared_xacts as prepared where prepared.database = @name order by prepared.gid
