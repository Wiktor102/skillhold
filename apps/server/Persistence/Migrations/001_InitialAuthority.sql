CREATE TABLE owner_account (
    singleton_id INTEGER PRIMARY KEY CHECK (singleton_id = 1),
    password_hash TEXT NOT NULL,
    created_at TEXT NOT NULL,
    password_changed_at TEXT NOT NULL
);

CREATE TABLE browser_sessions (
    session_id TEXT PRIMARY KEY,
    token_hash BLOB NOT NULL UNIQUE,
    csrf_hash BLOB NOT NULL,
    created_at TEXT NOT NULL,
    expires_at TEXT NOT NULL,
    revoked_at TEXT NULL,
    last_seen_at TEXT NOT NULL
);
CREATE INDEX ix_browser_sessions_expires_at ON browser_sessions(expires_at);

CREATE TABLE auth_throttles (
    throttle_key TEXT PRIMARY KEY,
    failure_count INTEGER NOT NULL,
    window_started_at TEXT NOT NULL,
    blocked_until TEXT NULL
);

CREATE TABLE pending_pairings (
    pairing_id TEXT PRIMARY KEY,
    pending_secret_hash BLOB NOT NULL UNIQUE,
    display_code TEXT NOT NULL,
    device_name TEXT NOT NULL,
    platform TEXT NOT NULL,
    agent_version TEXT NOT NULL,
    protocol_minimum INTEGER NOT NULL,
    protocol_maximum INTEGER NOT NULL,
    negotiated_protocol INTEGER NOT NULL,
    capabilities_json TEXT NOT NULL,
    state TEXT NOT NULL CHECK (state IN ('pending', 'approved', 'rejected', 'claimed', 'expired')),
    created_at TEXT NOT NULL,
    expires_at TEXT NOT NULL,
    decided_at TEXT NULL,
    claimed_at TEXT NULL,
    device_id TEXT NULL UNIQUE
);
CREATE INDEX ix_pending_pairings_state_expiry ON pending_pairings(state, expires_at);
CREATE INDEX ix_pending_pairings_display_code ON pending_pairings(display_code);

CREATE TABLE devices (
    device_id TEXT PRIMARY KEY,
    device_name TEXT NOT NULL,
    platform TEXT NOT NULL,
    agent_version TEXT NOT NULL,
    negotiated_protocol INTEGER NOT NULL,
    capabilities_json TEXT NOT NULL,
    status TEXT NOT NULL,
    created_at TEXT NOT NULL,
    last_seen_at TEXT NULL,
    revoked_at TEXT NULL
);

CREATE TABLE device_credentials (
    credential_id TEXT PRIMARY KEY,
    device_id TEXT NOT NULL REFERENCES devices(device_id) ON DELETE CASCADE,
    secret_hash BLOB NOT NULL UNIQUE,
    created_at TEXT NOT NULL,
    expires_at TEXT NOT NULL,
    last_used_at TEXT NULL,
    revoked_at TEXT NULL,
    replaced_by_id TEXT NULL REFERENCES device_credentials(credential_id) DEFERRABLE INITIALLY DEFERRED
);
CREATE INDEX ix_device_credentials_device ON device_credentials(device_id, revoked_at);

CREATE TABLE audit_events (
    event_id INTEGER PRIMARY KEY AUTOINCREMENT,
    event_type TEXT NOT NULL,
    actor_type TEXT NOT NULL,
    device_id TEXT NULL,
    created_at TEXT NOT NULL,
    detail TEXT NOT NULL
);
CREATE INDEX ix_audit_events_created_at ON audit_events(created_at DESC);
