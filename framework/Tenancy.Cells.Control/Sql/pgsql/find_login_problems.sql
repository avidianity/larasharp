select
    case
        when rolname = current_user
            then format('The control login %I may not change logins. Run as an administrator: alter role %I createrole', rolname, rolname)
        else format('The control login %I may not change login %I. Run as an administrator: grant %I to %I with admin true, inherit true', current_user, rolname, rolname, current_user)
    end as problem
from pg_roles
where
    (rolname = current_user and not (rolcreaterole or rolsuper))
    -- codeint-ignore-next-line function-on-filter-column -- The catalog has few rows, and only this function follows memberships.
    or (rolname = @login and not (pg_has_role(oid, 'usage') and pg_has_role(oid, 'member with admin option')))
