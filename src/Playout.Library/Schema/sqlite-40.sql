CREATE TABLE IF NOT EXISTS track_ending_overrides (
    track_id INTEGER NOT NULL PRIMARY KEY,
    fades    INTEGER NOT NULL CHECK (fades IN (0, 1)),
    FOREIGN KEY (track_id) REFERENCES tracks (id) ON DELETE CASCADE
);

UPDATE schema_info SET value = '40' WHERE name = 'version';
