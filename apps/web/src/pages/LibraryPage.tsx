import { newOperationId } from '../api/operationId';
import { useDeferredValue, useEffect, useRef, useState } from 'react';
import { Link, useNavigate } from 'react-router-dom';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { listSkills, mutateLibrary } from '../api/library';
import { ApiRequestError, describeApiError } from '../api/request';
import { bytesToBase64, textFile } from '../editor/files';
import styles from './LibraryPage.module.css';
import { useUnsavedChanges } from '../hooks/useUnsavedChanges';
export function LibraryPage({
  csrfToken = null,
  onSessionExpired,
}: {
  csrfToken?: string | null;
  onSessionExpired?: () => void;
}) {
  const [search, setSearch] = useState('');
  const deferredSearch = useDeferredValue(search);
  const [deleted, setDeleted] = useState(false);
  const [creating, setCreating] = useState(false);
  const [name, setName] = useState('');
  const [description, setDescription] = useState('');
  const [archive, setArchive] = useState<File | null>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const [createdId, setCreatedId] = useState<string | null>(null);
  const clearUnsaved = useUnsavedChanges(!createdId && !!(name || description || archive));
  const operation = useRef<{ key: string; id: string } | null>(null);
  const navigate = useNavigate();
  const client = useQueryClient();
  useEffect(() => {
    if (createdId) {
      clearUnsaved();
      navigate(`/skills/${createdId}`);
    }
  }, [createdId, navigate, clearUnsaved]);
  const query = useQuery({
    queryKey: ['library', deleted],
    queryFn: ({ signal }) => listSkills(deleted, signal),
  });
  useEffect(() => {
    if (query.error instanceof ApiRequestError && query.error.status === 401) onSessionExpired?.();
  }, [query.error, onSessionExpired]);
  async function create() {
    if (!csrfToken || busy) return;
    setBusy(true);
    setError('');
    try {
      const content = archive ? bytesToBase64(new Uint8Array(await archive.arrayBuffer())) : '';
      const key = JSON.stringify([name, description, content]);
      if (operation.current?.key !== key) operation.current = { key, id: newOperationId() };
      const result = await mutateLibrary(
        archive ? 'imports/archive' : 'skills',
        archive
          ? { operationId: operation.current.id, name, archiveBase64: content }
          : {
              operationId: operation.current.id,
              name,
              files: [
                textFile(
                  'SKILL.md',
                  `---\nname: ${name}\ndescription: ${JSON.stringify(description)}\n---\n\n# ${name}\n\n`,
                ),
              ],
            },
        csrfToken,
      );
      if (result.outcome === 'conflict') {
        setError('This change created a conflict. Open Conflicts to resolve it.');
        return;
      }
      await client.invalidateQueries({ queryKey: ['library'] });
      setCreatedId(result.skillId);
    } catch (error) {
      setError(describeApiError(error));
      if (error instanceof ApiRequestError && error.status === 401) onSessionExpired?.();
    } finally {
      setBusy(false);
    }
  }
  const rows =
    query.data?.skills.filter(
      (skill) =>
        (deleted ? skill.isDeleted : !skill.isDeleted) &&
        `${skill.name} ${skill.description ?? ''}`
          .toLowerCase()
          .includes(deferredSearch.toLowerCase()),
    ) ?? [];
  return (
    <div className={styles.page}>
      <header className={styles.header}>
        <h1>Library</h1>
        <button onClick={() => setCreating(!creating)}>
          {creating ? 'Close' : 'Create or import'}
        </button>
      </header>
      <nav className={styles.scope} aria-label="Library scope">
        <span aria-current="page">Shared</span>
        <Link to="/devices">Machine-local</Link>
        <Link to="/conflicts">Conflicts</Link>
      </nav>
      <div className={styles.filters}>
        <label>
          Search skills
          <input type="search" value={search} onChange={(event) => setSearch(event.target.value)} />
        </label>
        <label>
          Show
          <select
            value={deleted ? 'deleted' : 'live'}
            onChange={(event) => setDeleted(event.target.value === 'deleted')}
          >
            <option value="live">Live skills</option>
            <option value="deleted">Deleted skills</option>
          </select>
        </label>
      </div>
      {creating && (
        <form
          className={styles.form}
          onSubmit={(event) => {
            event.preventDefault();
            void create();
          }}
        >
          <label>
            Name
            <input
              required
              value={name}
              onChange={(event) => setName(event.target.value)}
              pattern={'[a-z0-9][a-z0-9\\-]*'}
              placeholder="my-skill"
            />
          </label>
          <label>
            Description
            <input
              required={!archive}
              value={description}
              onChange={(event) => setDescription(event.target.value)}
            />
          </label>
          <label>
            Import ZIP, optional
            <input
              type="file"
              accept=".zip,application/zip"
              onChange={(event) => setArchive(event.target.files?.[0] ?? null)}
            />
          </label>
          <button disabled={busy || !csrfToken}>
            {busy ? 'Saving…' : archive ? 'Import ZIP' : 'Create skill'}
          </button>
        </form>
      )}
      {error && (
        <p role="alert">
          {error} <Link to="/conflicts">Conflicts</Link>
        </p>
      )}
      {query.isPending && <p role="status">Loading skills…</p>}
      {query.isError && (
        <p role="alert">
          {describeApiError(query.error)}{' '}
          <button onClick={() => void query.refetch()}>Retry</button>
        </p>
      )}
      {query.isSuccess &&
        (rows.length ? (
          <ul className={styles.rows}>
            {rows.map((skill) => (
              <li key={skill.skillId}>
                <Link to={`/skills/${skill.skillId}`}>
                  <strong>{skill.name}</strong>
                  <span>{skill.description ?? 'No description'}</span>
                </Link>
                <span>{skill.isDeleted ? 'Deleted' : skill.validationStatus}</span>
              </li>
            ))}
          </ul>
        ) : (
          <p>
            No {deleted ? 'deleted ' : ''}skills
            {search ? ' match your search' : '. Create a skill or import a ZIP'}.
          </p>
        ))}
    </div>
  );
}
