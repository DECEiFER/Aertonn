-- NULL keeps the folder-based type.
ALTER TABLE tracks ADD COLUMN track_type TINYINT NULL;
CREATE INDEX tracks_type ON tracks(track_type);
UPDATE schema_info SET value = '35' WHERE name = 'version';
