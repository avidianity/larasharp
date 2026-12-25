update framework.cells
set status = @status, updated_at = now()
where
    id = @id and status = @changed_status
    and not exists (
        select from framework.operations as later
        where
            later.action = @action and later.status = 'done' and later.input ->> 'id' = cast(@id as text)
            -- codeint-ignore-next-line table-read-twice -- The first read finds this operation, and the second the ones that ended after it.
            and later.finished_at > (select operations.created_at from framework.operations where operations.id = @operation_id)
    )
