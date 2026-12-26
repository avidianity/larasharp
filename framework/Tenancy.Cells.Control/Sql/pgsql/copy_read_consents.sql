-- codeint-ignore-file select-without-filter-or-limit -- A consent that is not in this list was withdrawn.
select jsonb_build_array(consents.user_id, consents.client_id, consents.resource, consents.scope)::text, consents.granted_at
from only framework.oauth_consents as consents
