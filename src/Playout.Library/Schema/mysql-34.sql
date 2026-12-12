CREATE TABLE IF NOT EXISTS excluded_tracks (
    path VARCHAR(760) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin NOT NULL PRIMARY KEY
) ENGINE=InnoDB;

UPDATE schema_info SET value = '34' WHERE name = 'version';
