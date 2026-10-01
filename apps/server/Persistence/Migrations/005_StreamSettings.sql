CREATE TABLE stream_settings (
    id INTEGER PRIMARY KEY CHECK (id = 1),
    revision INTEGER NOT NULL CHECK (revision >= 0),
    streams_json TEXT NOT NULL
);

INSERT INTO stream_settings (id, revision, streams_json) VALUES (1, 0, '[]');
