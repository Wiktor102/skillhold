CREATE TABLE client_update_operations (
 operation_id TEXT PRIMARY KEY,
 request_json TEXT NOT NULL
);
CREATE TABLE client_update_jobs (
 job_id TEXT PRIMARY KEY,
 operation_id TEXT NOT NULL REFERENCES client_update_operations(operation_id),
 device_id TEXT NOT NULL REFERENCES devices(device_id),
 state TEXT NOT NULL,
 old_version TEXT NOT NULL,
 job_json TEXT NOT NULL,
 envelope_json TEXT NOT NULL,
 checkpoint_json TEXT NULL
);
CREATE UNIQUE INDEX ix_client_updates_active ON client_update_jobs(device_id)
 WHERE state NOT IN ('healthy','failed','rolled-back','cancelled');
CREATE INDEX ix_client_updates_operation ON client_update_jobs(operation_id);
