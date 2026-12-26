-- A used request has no row any more.
delete from only framework.oauth_requests as requests
where requests.id_hash <> all(cast(@ids as text []))
