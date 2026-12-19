-- $1 queue, $2 now, $3 expired reservation cutoff
select id
from framework.jobs
where queue = $1
  and ((reserved_at is null and available_at <= $2) or reserved_at <= $3)
order by id
limit 1
for update skip locked;
