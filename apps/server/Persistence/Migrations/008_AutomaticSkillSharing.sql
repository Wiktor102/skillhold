-- Retain legacy selections and observations as migration evidence. New clients
-- use only the agents destination; no migration removes third-party files.
CREATE TABLE skill_sharing_policy (
    skill_id TEXT PRIMARY KEY REFERENCES skills(skill_id),
    operation_id TEXT NOT NULL UNIQUE,
    expected_revision_id TEXT NOT NULL,
    retention TEXT NOT NULL CHECK(retention IN ('keep-all','keep-one')),
    keep_on_device_id TEXT REFERENCES devices(device_id),
    request_json TEXT NOT NULL
);

CREATE TABLE skill_sharing_operations (
    operation_id TEXT PRIMARY KEY,
    skill_id TEXT NOT NULL REFERENCES skills(skill_id),
    request_json TEXT NOT NULL,
    result_json TEXT NOT NULL
);
