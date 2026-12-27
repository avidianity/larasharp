delete from jobs where id = @id and reserved_at = round(unixepoch(@reserved_at, 'subsec') * 1000);
