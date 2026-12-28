select id, recipient_type, recipient_id, type, data::text, created_at, read_at
from framework.notifications
where recipient_type = @recipient_type and recipient_id = @recipient_id and read_at is null
order by created_at desc, id desc;
