delete from job_atomics
where rowid in (
    select rowid
    -- codeint-ignore-next-line table-read-twice -- SQLite does not always support LIMIT on DELETE.
    from job_atomics
    where expires_at <= cast(unixepoch('subsec') * 1000 as integer)
    order by expires_at
    limit 5000
);
