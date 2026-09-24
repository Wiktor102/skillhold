CREATE TABLE skills (
    skill_id TEXT PRIMARY KEY,
    name TEXT NOT NULL,
    canonical_revision_id TEXT NULL,
    is_deleted INTEGER NOT NULL DEFAULT 0 CHECK (is_deleted IN (0, 1)),
    validation_status TEXT NOT NULL DEFAULT 'valid',
    validation_detail TEXT NULL,
    canonical_path TEXT NULL,
    created_at TEXT NOT NULL,
    updated_at TEXT NOT NULL
);

CREATE TABLE skill_revisions (
    revision_id TEXT PRIMARY KEY,
    skill_id TEXT NOT NULL REFERENCES skills(skill_id) ON DELETE RESTRICT,
    parent_revision_id TEXT NULL REFERENCES skill_revisions(revision_id) ON DELETE RESTRICT,
    operation_id TEXT NOT NULL,
    name TEXT NOT NULL,
    manifest_json TEXT NOT NULL,
    storage_key TEXT NULL,
    is_tombstone INTEGER NOT NULL CHECK (is_tombstone IN (0, 1)),
    description TEXT NULL,
    provenance TEXT NULL,
    source TEXT NOT NULL,
    created_at TEXT NOT NULL
);
CREATE INDEX ix_skill_revisions_skill_created ON skill_revisions(skill_id, created_at DESC);
CREATE UNIQUE INDEX ux_skill_revisions_operation ON skill_revisions(operation_id);

CREATE TABLE library_operations (
    operation_id TEXT PRIMARY KEY,
    request_hash TEXT NOT NULL,
    kind TEXT NOT NULL,
    skill_id TEXT NOT NULL,
    outcome TEXT NOT NULL,
    revision_id TEXT NULL,
    conflict_id TEXT NULL,
    result_json TEXT NOT NULL,
    created_at TEXT NOT NULL
);

CREATE TABLE library_conflicts (
    conflict_id TEXT PRIMARY KEY,
    skill_id TEXT NOT NULL REFERENCES skills(skill_id) ON DELETE RESTRICT,
    canonical_revision_id TEXT NOT NULL REFERENCES skill_revisions(revision_id) ON DELETE RESTRICT,
    incoming_revision_id TEXT NOT NULL REFERENCES skill_revisions(revision_id) ON DELETE RESTRICT,
    expected_base_revision_id TEXT NOT NULL,
    status TEXT NOT NULL CHECK (status IN ('open', 'resolved')),
    resolution_operation_id TEXT NULL,
    resolution_revision_id TEXT NULL,
    created_at TEXT NOT NULL,
    resolved_at TEXT NULL
);
CREATE INDEX ix_library_conflicts_skill_status ON library_conflicts(skill_id, status);

CREATE TABLE library_change_log (
    cursor INTEGER PRIMARY KEY AUTOINCREMENT,
    event_id TEXT NOT NULL UNIQUE,
    kind TEXT NOT NULL,
    skill_id TEXT NOT NULL,
    revision_id TEXT NOT NULL,
    operation_id TEXT NOT NULL,
    committed_at TEXT NOT NULL
);
CREATE INDEX ix_library_change_log_cursor ON library_change_log(cursor);

CREATE TABLE library_journal (
    operation_id TEXT PRIMARY KEY,
    skill_id TEXT NOT NULL,
    revision_id TEXT NOT NULL,
    storage_key TEXT NOT NULL,
    manifest_json TEXT NOT NULL,
    state TEXT NOT NULL CHECK (state IN ('prepared', 'committed', 'acknowledged')),
    updated_at TEXT NOT NULL
);

CREATE TABLE canonical_identities (
    skill_id TEXT PRIMARY KEY REFERENCES skills(skill_id) ON DELETE RESTRICT,
    directory_name TEXT NOT NULL,
    last_manifest_hash TEXT NOT NULL,
    last_seen_at TEXT NOT NULL
);
