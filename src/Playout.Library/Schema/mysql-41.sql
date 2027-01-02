ALTER TABLE tracks ADD COLUMN ramp_1_start_offset DOUBLE NULL AFTER intro;
ALTER TABLE tracks ADD COLUMN ramp_2_start_offset DOUBLE NULL AFTER intro_2;
ALTER TABLE tracks ADD COLUMN ramp_3_start_offset DOUBLE NULL AFTER intro_3;

UPDATE schema_info SET value = '41' WHERE name = 'version';
