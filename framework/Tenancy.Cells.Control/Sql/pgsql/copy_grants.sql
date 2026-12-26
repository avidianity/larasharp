-- codeint-ignore-file select-without-filter-or-limit -- The rows come from a parameter.
-- codeint-ignore-file tables-without-join-condition -- The function gives the rights of one list.
-- One row for each right in each list of rights.
select
    lists.position::integer - 1,
    rights.privilege_type,
    rights.is_grantable,
    coalesce(pg_get_userbyid(nullif(rights.grantee, 0))::text, ''),
    pg_get_userbyid(rights.grantor)::text
from unnest(cast(@rights as text [])) with ordinality as lists (rights, position)
cross join aclexplode(lists.rights::aclitem []) as rights
