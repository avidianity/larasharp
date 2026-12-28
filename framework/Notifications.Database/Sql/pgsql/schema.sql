select case
    when to_regclass('framework.notifications') is null
        then 'framework.notifications is missing. Run ''dotnet run --project app -- migrations:publish'' and ''dotnet run --project app -- migrate''.'
    when not (has_table_privilege('framework.notifications', 'SELECT')
        and has_table_privilege('framework.notifications', 'INSERT')
        and has_table_privilege('framework.notifications', 'UPDATE')
        and has_table_privilege('framework.notifications', 'DELETE'))
        then 'framework.notifications requires SELECT, INSERT, UPDATE and DELETE permissions.'
end;
