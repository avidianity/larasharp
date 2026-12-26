-- codeint-ignore-file function-on-filter-column -- The catalog has few rows, and the function gives the answer that PostgreSQL itself uses.
select format('the control login may not read the large object %s, because its owner lost that right', objects.oid)
from pg_largeobject_metadata as objects
inner join pg_roles as selves on selves.rolname = current_user
where objects.lomacl is not null and not selves.rolsuper and not exists (
    select 1
    from aclexplode(objects.lomacl) as rights
    where rights.privilege_type = 'SELECT' and (rights.grantee = 0 or pg_has_role(rights.grantee, 'usage'))
)
