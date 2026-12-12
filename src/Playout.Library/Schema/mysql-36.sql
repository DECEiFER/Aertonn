ALTER TABLE tracks ADD COLUMN intro_2 DOUBLE NULL;
ALTER TABLE tracks ADD COLUMN intro_3 DOUBLE NULL;
UPDATE schema_info SET value = '36' WHERE name = 'version';
