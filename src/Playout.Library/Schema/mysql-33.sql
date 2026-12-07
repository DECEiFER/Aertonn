-- Optional Pro sign-in credentials. Only the digest of each device's token is stored.
CREATE TABLE IF NOT EXISTS pro_login_tokens (
    digest CHAR(64) CHARACTER SET ascii NOT NULL PRIMARY KEY,
    user_id BIGINT NOT NULL,
    INDEX pro_login_tokens_user (user_id),
    FOREIGN KEY (user_id) REFERENCES users(id) ON DELETE CASCADE
) ENGINE=InnoDB;

UPDATE schema_info SET value = '33' WHERE name = 'version';
