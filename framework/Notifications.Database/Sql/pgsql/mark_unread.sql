update framework.notifications
set read_at = null
where id = @id and recipient_id = @recipient_id and read_at is not null;
