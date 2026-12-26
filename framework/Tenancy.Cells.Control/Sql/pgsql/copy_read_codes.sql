select codes.hash, codes.used_at from only framework.oauth_codes as codes where codes.used_at is not null
