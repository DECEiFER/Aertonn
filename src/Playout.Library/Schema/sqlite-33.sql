-- Optional Pro sign-in credentials. Only the digest of each device's token is stored.
CREATE TABLE IF NOT EXISTS pro_login_tokens (
    digest TEXT PRIMARY KEY NOT NULL,
    user_id INTEGER NOT NULL REFERENCES users(id) ON DELETE CASCADE
);
CREATE INDEX IF NOT EXISTS pro_login_tokens_user ON pro_login_tokens(user_id);

UPDATE schema_info SET value = '33' WHERE name = 'version';
