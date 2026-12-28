delete from notifications
where id = @id and recipient_type = @recipient_type and recipient_id = @recipient_id;
