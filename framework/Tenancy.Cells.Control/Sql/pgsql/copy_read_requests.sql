-- codeint-ignore-file select-without-filter-or-limit -- A request that is not in this list was used.
select requests.id_hash, requests.expires_at from only framework.oauth_requests as requests
