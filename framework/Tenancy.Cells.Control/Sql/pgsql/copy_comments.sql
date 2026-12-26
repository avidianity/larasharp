-- codeint-ignore-file tables-without-join-condition -- The function runs once for each row and gives one row or a few.
select
    format('%s %s', comments.classoid::regclass, comments.objoid),
    'comment of ' || objects.type,
    objects.identity,
    comments.description
from pg_description as comments
cross join pg_identify_object(comments.classoid, comments.objoid, comments.objsubid) as objects
where comments.objoid >= 16384 or (comments.classoid = 'pg_namespace'::regclass and comments.objoid = to_regnamespace('public'))
