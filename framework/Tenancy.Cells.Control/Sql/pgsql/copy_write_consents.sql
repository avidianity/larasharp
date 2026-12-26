-- codeint-ignore-file function-on-filter-column -- The whole table is compared.
-- A withdrawn consent has no row any more.
delete from only framework.oauth_consents as consents
where jsonb_build_array(consents.user_id, consents.client_id, consents.resource, consents.scope)::text <> all(cast(@ids as text []))
