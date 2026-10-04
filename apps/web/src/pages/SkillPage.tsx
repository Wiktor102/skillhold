import { newOperationId } from '../api/operationId';
import { useEffect, useRef, useState } from 'react';
import { Link, useParams } from 'react-router-dom';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { exportUrl, getHistory, getSkill, getSnapshot, mutateLibrary } from '../api/library';
import { ApiRequestError, describeApiError } from '../api/request';
import { SkillFilesEditor } from '../components/SkillFilesEditor';
import { readDraft, writeDraft, type SharedDraft } from '../editor/files';
import { useUnsavedChanges } from '../hooks/useUnsavedChanges';
import styles from './SkillPage.module.css';
export function SkillPage({
  csrfToken,
  onSessionExpired,
}: {
  csrfToken: string | null;
  onSessionExpired?: () => void;
}) {
  const { skillId = '' } = useParams();
  return (
    <SkillEditor
      key={skillId}
      skillId={skillId}
      csrfToken={csrfToken}
      onSessionExpired={onSessionExpired}
    />
  );
}
function SkillEditor({
  skillId,
  csrfToken,
  onSessionExpired,
}: {
  skillId: string;
  csrfToken: string | null;
  onSessionExpired?: () => void;
}) {
  const client = useQueryClient();
  const detail = useQuery({
    queryKey: ['library', skillId],
    queryFn: ({ signal }) => getSkill(skillId, signal),
  });
  const snapshot = useQuery({
    queryKey: ['library', skillId, 'snapshot', detail.data?.skill.revisionId],
    queryFn: ({ signal }) => getSnapshot(skillId, detail.data?.skill.revisionId, signal),
    enabled: !!detail.data,
  });
  const history = useQuery({
    queryKey: ['library', skillId, 'history'],
    queryFn: ({ signal }) => getHistory(skillId, signal),
  });
  const [draft, setDraft] = useState<SharedDraft | null>(() => readDraft(skillId));
  const [editSession, setEditSession] = useState(0);
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState('');
  const [error, setError] = useState('');
  const [showHistory, setShowHistory] = useState(false);
  const actionOperation = useRef<{ key: string; id: string } | null>(null);
  const base = snapshot.data;
  const current =
    draft ??
    (base
      ? {
          version: 1 as const,
          baseRevisionId: base.revisionId,
          name: base.name,
          files: base.files,
          operationId: '',
        }
      : null);
  const dirty = draft !== null;
  useUnsavedChanges(dirty);
  useEffect(() => {
    writeDraft(skillId, draft);
  }, [skillId, draft]);
  useEffect(() => {
    const failure = detail.error ?? snapshot.error ?? history.error;
    if (failure instanceof ApiRequestError && failure.status === 401) onSessionExpired?.();
  }, [detail.error, snapshot.error, history.error, onSessionExpired]);
  const stale =
    !!current && !!detail.data && current.baseRevisionId !== detail.data.skill.revisionId;
  function change(patch: Partial<Pick<SharedDraft, 'name' | 'files'>>) {
    if (!current) return;
    const operationId = newOperationId();
    setDraft((previous) => ({ ...(previous ?? current), ...patch, operationId }));
    setMessage('');
  }
  async function mutate(action: 'save' | 'delete' | 'restore', revisionId?: string) {
    if (!current || !csrfToken || busy) return;
    setBusy(true);
    setError('');
    setMessage('');
    try {
      const key = JSON.stringify([action, current.baseRevisionId, revisionId]);
      if (actionOperation.current?.key !== key)
        actionOperation.current = { key, id: newOperationId() };
      const operationId =
        action === 'save' ? current.operationId || newOperationId() : actionOperation.current.id;
      const common = { operationId, expectedBaseRevisionId: current.baseRevisionId };
      const body =
        action === 'save'
          ? { ...common, name: current.name, files: current.files }
          : action === 'restore'
            ? { ...common, revisionId: revisionId! }
            : common;
      const result = await mutateLibrary(
        `skills/${skillId}/${action === 'save' ? 'revisions' : action}`,
        body,
        csrfToken,
      );
      if (result.outcome === 'conflict') {
        setError('Your version was preserved as a conflict. Resolve it in Conflicts.');
        await client.invalidateQueries({ queryKey: ['conflicts'] });
        return;
      }
      if (!result.revisionId)
        throw new Error('The server did not return a saved revision. Your draft is retained.');
      // Keep the editor frozen until accepted bytes replace its old base.
      await client.cancelQueries({ queryKey: ['library', skillId] });
      const accepted = await getSnapshot(skillId, result.revisionId);
      client.setQueryData(['library', skillId, 'snapshot', result.revisionId], accepted);
      if (detail.data)
        client.setQueryData(['library', skillId], {
          ...detail.data,
          skill: {
            ...detail.data.skill,
            name: accepted.name,
            revisionId: accepted.revisionId,
            isDeleted: accepted.isTombstone,
          },
        });
      setDraft(null);
      writeDraft(skillId, null);
      setMessage(
        action === 'save'
          ? 'Saved on server. Device delivery is shown in Devices.'
          : action === 'delete'
            ? 'Skill deleted. Its history remains available.'
            : 'Revision restored.',
      );
      await client.invalidateQueries({ queryKey: ['library'] });
    } catch (error) {
      setError(describeApiError(error));
      if (error instanceof ApiRequestError && error.status === 401) onSessionExpired?.();
    } finally {
      setBusy(false);
    }
  }
  function discard() {
    if (!dirty || window.confirm('Discard your unsaved changes and load the server version?')) {
      setEditSession((value) => value + 1);
      setDraft(null);
      writeDraft(skillId, null);
      void detail.refetch();
      void snapshot.refetch();
      setMessage('');
    }
  }
  return (
    <div className={styles.page}>
      <Link to="/">Library</Link>
      <header className={styles.header}>
        <h1>{detail.data?.skill.name ?? 'Skill'}</h1>
        <div className={styles.actions}>
          <a href={exportUrl(skillId)}>Export ZIP</a>
          <button onClick={() => void detail.refetch()} disabled={busy}>
            Refresh
          </button>
          <button onClick={() => setShowHistory(!showHistory)} aria-expanded={showHistory}>
            History
          </button>
        </div>
      </header>
      {detail.isPending || snapshot.isPending ? <p role="status">Loading skill…</p> : null}
      {(detail.isError || snapshot.isError) && (
        <p role="alert">
          {describeApiError(detail.error ?? snapshot.error)}{' '}
          <button
            onClick={() => {
              void detail.refetch();
              void snapshot.refetch();
            }}
          >
            Retry
          </button>
        </p>
      )}
      {stale && (
        <div className={styles.notice} role="status">
          The server has a newer revision. Your draft is unchanged.{' '}
          <button onClick={discard}>Discard draft and reload</button>
          <span>Save this draft to preserve it as a conflict.</span>
        </div>
      )}
      {error && (
        <p role="alert">
          {error} <Link to="/conflicts">Open Conflicts</Link>
        </p>
      )}
      {message && <p role="status">{message}</p>}
      {current && (
        <>
          <div className={styles.controls}>
            <label>
              Skill name
              <input
                value={current.name}
                disabled={busy || (detail.data?.skill.isDeleted && !dirty)}
                onChange={(event) => change({ name: event.target.value })}
              />
            </label>
            <span>
              {dirty ? 'Unsaved draft' : 'Saved'}
              {detail.data?.skill.isDeleted ? ' · Deleted' : ''}
            </span>
            <button disabled={!dirty || busy || !csrfToken} onClick={() => void mutate('save')}>
              {busy ? 'Saving…' : 'Save'}
            </button>
            {dirty && (
              <button disabled={busy} onClick={discard}>
                Discard changes
              </button>
            )}
          </div>
          <SkillFilesEditor
            editSessionKey={`${current.baseRevisionId}:${editSession}`}
            files={current.files}
            onChange={(files) => change({ files })}
            readOnly={busy || (detail.data?.skill.isDeleted && !dirty)}
            onSave={() => {
              if (dirty) void mutate('save');
            }}
            saving={busy}
          />
          <div className={styles.footer}>
            <Link to="/devices">Manage device selections</Link>
            <button
              disabled={busy || dirty || !csrfToken || detail.data?.skill.isDeleted}
              onClick={() => {
                if (
                  window.confirm(
                    'Delete this shared skill from the library and all managed devices?',
                  )
                )
                  void mutate('delete');
              }}
            >
              Delete shared skill
            </button>
          </div>
        </>
      )}
      {showHistory && (
        <section className={styles.history}>
          <h2>History</h2>
          {history.isPending && <p>Loading history…</p>}
          {history.isError && <p role="alert">{describeApiError(history.error)}</p>}
          <ul>
            {history.data?.revisions.map((revision) => (
              <li key={revision.revisionId}>
                <span>
                  {new Date(revision.createdAt).toLocaleString()} · {revision.name} ·{' '}
                  {revision.isTombstone ? 'Deleted' : revision.source}
                </span>
                <a href={exportUrl(skillId, revision.revisionId)}>Export</a>
                <button
                  disabled={
                    busy ||
                    dirty ||
                    !csrfToken ||
                    revision.isTombstone ||
                    revision.revisionId === detail.data?.skill.revisionId
                  }
                  onClick={() => {
                    if (window.confirm('Restore this revision as the current shared skill?'))
                      void mutate('restore', revision.revisionId);
                  }}
                >
                  Restore
                </button>
              </li>
            ))}
          </ul>
        </section>
      )}
    </div>
  );
}
