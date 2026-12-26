-- A process that sleeps inside a change must not block the next one for ever.
select set_config('idle_in_transaction_session_timeout', '20s', true), pg_advisory_xact_lock(792640036)
