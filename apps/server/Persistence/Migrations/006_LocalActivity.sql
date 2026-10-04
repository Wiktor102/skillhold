CREATE TABLE local_skill_activity (
    sequence INTEGER PRIMARY KEY AUTOINCREMENT,
    event_id TEXT NOT NULL UNIQUE,
    operation_id TEXT NOT NULL UNIQUE,
    source_device_id TEXT NOT NULL REFERENCES devices(device_id),
    skill_id TEXT NOT NULL,
    base_revision_id TEXT NOT NULL,
    revision_id TEXT NOT NULL,
    committed_at TEXT NOT NULL
);
