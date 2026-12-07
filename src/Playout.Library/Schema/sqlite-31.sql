-- Short-lived UDP subscriptions for station settings changes.
CREATE TABLE IF NOT EXISTS station_change_subscriptions (
    station_id INTEGER NOT NULL REFERENCES stations(id) ON DELETE CASCADE,
    token TEXT NOT NULL,
    addresses TEXT NOT NULL,
    port INTEGER NOT NULL,
    expires_at TEXT NOT NULL,
    PRIMARY KEY (station_id, token)
);

UPDATE schema_info SET value = '31' WHERE name = 'version';
