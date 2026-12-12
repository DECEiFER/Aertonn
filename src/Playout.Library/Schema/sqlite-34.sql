CREATE TABLE IF NOT EXISTS excluded_tracks (
    path TEXT NOT NULL PRIMARY KEY
);

UPDATE schema_info SET value = '34' WHERE name = 'version';
