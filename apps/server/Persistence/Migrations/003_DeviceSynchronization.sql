CREATE TABLE device_skill_observations (
    device_id TEXT NOT NULL REFERENCES devices(device_id) ON DELETE CASCADE,
    skill_id TEXT NOT NULL REFERENCES skills(skill_id) ON DELETE RESTRICT,
    local_stored_revision_id TEXT NULL,
    acknowledged_operation_id TEXT NULL,
    status TEXT NOT NULL CHECK (status IN ('pending', 'syncing', 'applied', 'conflict', 'failed')),
    error_code TEXT NULL,
    error_message TEXT NULL,
    observed_at TEXT NOT NULL,
    PRIMARY KEY (device_id, skill_id)
);
CREATE INDEX ix_device_skill_observations_status
    ON device_skill_observations(device_id, status, observed_at);
