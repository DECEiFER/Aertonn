CREATE TABLE IF NOT EXISTS library_access (
    id              TINYINT NOT NULL PRIMARY KEY CHECK (id = 1),
    require_sign_in TINYINT NOT NULL DEFAULT 1
) ENGINE = InnoDB;

INSERT IGNORE INTO library_access (id) VALUES (1);

UPDATE schema_info SET value = '38' WHERE name = 'version';
