SELECT CASE WHEN expires > $3 THEN value END FROM framework.cache_entries WHERE scope = $1 AND key = $2
