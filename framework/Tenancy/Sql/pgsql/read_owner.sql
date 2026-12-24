select tenant_id, seeded_at is not null
from framework.tenant_owner
limit 1;
