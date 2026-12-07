-- Assisted plays remain in history but do not count toward rotation.
ALTER TABLE plays ADD COLUMN counts_for_rotation TINYINT NOT NULL DEFAULT 1;

UPDATE schema_info SET value = '32' WHERE name = 'version';
