-- One row is the only right answer, so a second one is enough to refuse.
select tenant_id
from only framework.tenant_owner
limit 2
