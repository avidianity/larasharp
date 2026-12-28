insert into framework.notifications (id, recipient_type, recipient_id, type, data, created_at, read_at)
values (@id, @recipient_type, @recipient_id, @type, cast(@data as jsonb), @created_at, @read_at)
on conflict (id) do nothing;
