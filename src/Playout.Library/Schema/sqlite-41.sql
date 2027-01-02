-- Match the MySQL column order. LibraryDb runs this transaction with foreign keys disabled
-- so references to the original track IDs survive the table replacement.
CREATE TABLE tracks_new (
    id              INTEGER PRIMARY KEY,
    path            TEXT    NOT NULL UNIQUE,
    file_size       INTEGER NOT NULL DEFAULT 0,
    file_modified   TEXT    NULL,
    title           TEXT    NOT NULL DEFAULT '',
    artist          TEXT    NOT NULL DEFAULT '',
    album           TEXT    NOT NULL DEFAULT '',
    genre           TEXT    NOT NULL DEFAULT '',
    year            INTEGER NULL,
    isrc            TEXT    NULL,
    duration        REAL    NOT NULL DEFAULT 0,
    track_type      INTEGER NULL,
    category_id     INTEGER NULL REFERENCES categories(id) ON DELETE SET NULL,
    tempo           INTEGER NULL,
    voice           TEXT    NULL,
    language        TEXT    NULL,
    enabled         INTEGER NOT NULL DEFAULT 1,
    missing         INTEGER NOT NULL DEFAULT 0,
    added_at        TEXT    NOT NULL,
    updated_at      TEXT    NOT NULL,
    search          TEXT    NOT NULL DEFAULT '',
    cue_in          REAL    NULL,
    intro           REAL    NULL,
    ramp_1_start_offset REAL NULL,
    intro_2         REAL    NULL,
    ramp_2_start_offset REAL NULL,
    intro_3         REAL    NULL,
    ramp_3_start_offset REAL NULL,
    outro           REAL    NULL,
    mix             REAL    NULL,
    cue_out         REAL    NULL,
    cues_updated_at TEXT    NULL,
    energy          INTEGER NULL,
    erc_portuguese  INTEGER NULL,
    erc_nationality TEXT    NULL,
    erc_release     TEXT    NULL,
    play_from       TEXT    NULL,
    play_until      TEXT    NULL,
    play_days       TEXT    NULL,
    play_hours      TEXT    NULL,
    max_day         INTEGER NULL,
    max_week        INTEGER NULL,
    not_for_web     INTEGER NOT NULL DEFAULT 0,
    cues_auto       INTEGER NOT NULL DEFAULT 0,
    cues_auto_size  INTEGER NULL
);

INSERT INTO tracks_new (
    id, path, file_size, file_modified, title, artist, album, genre, year, isrc, duration, track_type,
    category_id, tempo, voice, language, enabled, missing, added_at, updated_at, search,
    cue_in, intro, intro_2, intro_3, outro, mix, cue_out, cues_updated_at, energy,
    erc_portuguese, erc_nationality, erc_release, play_from, play_until, play_days, play_hours,
    max_day, max_week, not_for_web, cues_auto, cues_auto_size
)
SELECT
    id, path, file_size, file_modified, title, artist, album, genre, year, isrc, duration, track_type,
    category_id, tempo, voice, language, enabled, missing, added_at, updated_at, search,
    cue_in, intro, intro_2, intro_3, outro, mix, cue_out, cues_updated_at, energy,
    erc_portuguese, erc_nationality, erc_release, play_from, play_until, play_days, play_hours,
    max_day, max_week, not_for_web, cues_auto, cues_auto_size
FROM tracks;

DROP TABLE tracks;
ALTER TABLE tracks_new RENAME TO tracks;

CREATE INDEX tracks_artist_title ON tracks (artist COLLATE NOCASE, title COLLATE NOCASE);
CREATE INDEX tracks_category ON tracks (category_id);
CREATE INDEX tracks_cues_updated ON tracks (cues_updated_at);
CREATE INDEX tracks_type ON tracks (track_type) WHERE track_type IS NOT NULL;

UPDATE schema_info SET value = '41' WHERE name = 'version';
