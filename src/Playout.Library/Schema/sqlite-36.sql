ALTER TABLE tracks ADD COLUMN intro_2 REAL NULL;
ALTER TABLE tracks ADD COLUMN intro_3 REAL NULL;
UPDATE schema_info SET value = '36' WHERE name = 'version';
