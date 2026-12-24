select count(*) = 0 from sqlite_master where name not like 'sqlite\_%' escape '\';
