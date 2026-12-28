update framework.notifications
set read_at = @read_at
where recipient_type = @recipient_type and recipient_id = @recipient_id and read_at is null;
