select id, name, status, version_line, version, api_url, database_server, database_login, description::text
from framework.cells
where cast(@name as text) is null or name = @name
order by name
