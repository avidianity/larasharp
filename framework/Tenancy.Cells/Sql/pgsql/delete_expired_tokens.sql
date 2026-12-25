delete from framework.revoked_tokens
where token_id in (
    select token_id
    -- codeint-ignore-next-line table-read-twice -- DELETE has no LIMIT and cannot skip rows that another request deletes.
    from framework.revoked_tokens
    where expires_at <= @expired_before
    order by expires_at
    limit 100
    for update skip locked
)
