-- Names of a tenant never replace a name of PostgreSQL, and PostgreSQL prints them with their schema.
-- Equal rows give equal text only when both servers print values in the same way.
-- After a crash of the server, each finished change must still be there, also when the server does not wait for its log by default.
select
    set_config('search_path', 'pg_catalog', false),
    set_config('row_security', 'off', false),
    set_config('TimeZone', 'UTC', false),
    set_config('DateStyle', 'ISO, YMD', false),
    set_config('IntervalStyle', 'postgres', false),
    set_config('extra_float_digits', '3', false),
    set_config('bytea_output', 'hex', false),
    set_config('lc_monetary', 'C', false),
    set_config('xmlbinary', 'base64', false),
    set_config('quote_all_identifiers', 'off', false),
    set_config('default_transaction_read_only', 'off', false),
    set_config('statement_timeout', '0', false),
    set_config('transaction_timeout', '0', false),
    set_config('lock_timeout', '30s', false),
    set_config('idle_in_transaction_session_timeout', '0', false),
    set_config('client_connection_check_interval', '2s', false),
    set_config('tcp_keepalives_idle', '15', false),
    set_config('tcp_keepalives_interval', '5', false),
    set_config('tcp_keepalives_count', '3', false),
    set_config('synchronous_commit', case current_setting('synchronous_commit') when 'off' then 'on' else current_setting('synchronous_commit') end, false)
