insert into framework.operations (id, action, input, requested_by)
values (@id, @action, cast(@input as jsonb), @requested_by)
