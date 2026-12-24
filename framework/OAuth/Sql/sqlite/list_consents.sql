select client_id, resource, scope, granted_at
from oauth_consents
where user_id = @user_id
order by client_id, resource, scope;
