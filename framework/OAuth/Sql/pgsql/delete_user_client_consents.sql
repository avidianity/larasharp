delete from framework.oauth_consents
where user_id = @user_id and client_id = @client_id;
