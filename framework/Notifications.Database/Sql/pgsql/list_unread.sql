select id, recipient_id, type, data, created_at, read_at
from framework.notifications
where recipient_id = @recipient_id and read_at is null
order by created_at desc, id desc;
