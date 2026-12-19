CREATE TABLE IF NOT EXISTS studio_audio_guard (
    station_id  BIGINT NOT NULL PRIMARY KEY,
    needs_drain TINYINT NOT NULL,
    FOREIGN KEY (station_id) REFERENCES stations (id) ON DELETE CASCADE
) ENGINE = InnoDB;

INSERT IGNORE INTO studio_audio_guard (station_id, needs_drain)
SELECT stations.id, 1 FROM stations
WHERE EXISTS (SELECT 1 FROM studios WHERE station_id = stations.id AND on_air <> 0);

UPDATE schema_info SET value = '39' WHERE name = 'version';
