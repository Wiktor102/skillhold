CREATE TABLE device_deployment_inventory (
    device_id TEXT PRIMARY KEY REFERENCES devices(device_id),
    metadata_json TEXT NOT NULL,
    reported_at TEXT NOT NULL
);
CREATE TABLE device_deployment_selections (
    device_id TEXT NOT NULL REFERENCES devices(device_id),
    target_id TEXT NOT NULL,
    skill_id TEXT NOT NULL,
    selection_json TEXT NOT NULL,
    operation_id TEXT NOT NULL,
    PRIMARY KEY(device_id, target_id, skill_id)
);
CREATE TABLE device_deployment_operations (
    operation_id TEXT PRIMARY KEY,
    device_id TEXT NOT NULL REFERENCES devices(device_id),
    request_json TEXT NOT NULL,
    result_json TEXT NOT NULL
);
CREATE TABLE device_deployment_observations (
    device_id TEXT NOT NULL REFERENCES devices(device_id),
    target_id TEXT NOT NULL,
    skill_id TEXT NOT NULL,
    observation_json TEXT NOT NULL,
    PRIMARY KEY(device_id, target_id, skill_id)
);
CREATE TABLE device_deployment_report_sequences (
    device_id TEXT PRIMARY KEY REFERENCES devices(device_id),
    sequence INTEGER NOT NULL
);
