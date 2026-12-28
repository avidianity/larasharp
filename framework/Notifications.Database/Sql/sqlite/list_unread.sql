select id, recipient_type, recipient_id, type, data, created_at, read_at
from notifications
where recipient_type = @recipient_type and recipient_id = @recipient_id and read_at is null
order by created_at desc, id desc;
