select value, ceil(extract(epoch from expires_at - clock_timestamp()) * 1000)::bigint from framework.job_atomics where key = @key and expires_at > clock_timestamp();
