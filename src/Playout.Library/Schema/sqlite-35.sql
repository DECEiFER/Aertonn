-- NULL keeps the folder-based type.
ALTER TABLE tracks ADD COLUMN track_type INTEGER NULL;
CREATE INDEX IF NOT EXISTS tracks_type ON tracks(track_type) WHERE track_type IS NOT NULL;
UPDATE schema_info SET value = '35' WHERE name = 'version';
