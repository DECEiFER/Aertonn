-- Short-lived UDP subscriptions for station settings changes.
CREATE TABLE IF NOT EXISTS station_change_subscriptions (
    station_id BIGINT NOT NULL,
    token CHAR(64) CHARACTER SET ascii NOT NULL,
    addresses TEXT NOT NULL,
    port INT NOT NULL,
    expires_at CHAR(20) NOT NULL,
    PRIMARY KEY (station_id, token),
    FOREIGN KEY (station_id) REFERENCES stations(id) ON DELETE CASCADE
) ENGINE=InnoDB;

UPDATE schema_info SET value = '31' WHERE name = 'version';
