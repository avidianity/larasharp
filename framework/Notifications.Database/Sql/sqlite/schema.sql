select 'notifications is missing. Run ''larasharp migrations:publish'' and ''larasharp migrate''.'
where not exists (
    select 1 from sqlite_master where type = 'table' and name = 'notifications'
);
