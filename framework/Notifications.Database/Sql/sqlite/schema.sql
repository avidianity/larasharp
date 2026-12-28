select 'notifications is missing. Run ''dotnet run --project app -- migrations:publish'' and ''dotnet run --project app -- migrate''.'
where not exists (
    select 1 from sqlite_master where type = 'table' and name = 'notifications'
);
