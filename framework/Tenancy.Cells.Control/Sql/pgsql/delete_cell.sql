delete from framework.cell_instances
where cell_id = (select cells.id from framework.cells where cells.id = @id and cells.status = 'creating');
delete from framework.cells
where id = @id and status = 'creating'
