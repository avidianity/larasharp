select name
from framework.cells
-- codeint-ignore-next-line filter-on-unindexed-column -- A deployment has only a few cells.
where status <> 'retired'
order by name
limit 1
