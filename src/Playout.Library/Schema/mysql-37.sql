-- Match the SQLite column order for new libraries and upgrades.
ALTER TABLE tracks
    MODIFY COLUMN track_type TINYINT NULL AFTER duration,
    MODIFY COLUMN intro_2 DOUBLE NULL AFTER intro,
    MODIFY COLUMN intro_3 DOUBLE NULL AFTER intro_2;

UPDATE schema_info SET value = '37' WHERE name = 'version';
