update framework.operations
set status = case when cast(@error as text) is null then 'done' else 'failed' end, error = cast(@error as text), finished_at = now()
where id = @id
