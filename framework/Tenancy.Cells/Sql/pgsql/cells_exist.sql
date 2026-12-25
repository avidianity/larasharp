select name
from framework.cells
where status <> 'retired'
order by name
limit 1
