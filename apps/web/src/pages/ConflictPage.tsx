import { newOperationId } from '../api/operationId';
import type { components } from '@skillhold/api-client';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useEffect, useRef, useState } from 'react';
import {
  fetchConflicts,
  fetchVariants,
  resolveConflict,
  type Conflict,
  type Snapshot,
} from '../api/conflicts';
import { ApiRequestError, describeApiError } from '../api/request';
import styles from './ConflictPage.module.css';
type Props = { csrfToken: string | null; onSessionExpired?: () => void };
function decode(content: string) {
  const bytes = Uint8Array.from(atob(content), (character) => character.charCodeAt(0));
  try {
    const text = new TextDecoder('utf-8', { fatal: true }).decode(bytes);
    return { bytes, text: text.includes('\0') ? null : text };
  } catch {
    return { bytes, text: null };
  }
}
function Variant({ title, snapshot }: { title: string; snapshot: Snapshot }) {
  const hashes = useQuery({
    queryKey: ['snapshot-hashes', snapshot.revisionId],
    queryFn: async () =>
      Object.fromEntries(
        await Promise.all(
          snapshot.files.map(async (file) => {
            const buffer = Uint8Array.from(atob(file.contentBase64), (character) =>
              character.charCodeAt(0),
            );
            const digest = crypto.subtle
              ? new Uint8Array(await crypto.subtle.digest('SHA-256', buffer))
              : (await import('@noble/hashes/sha2.js')).sha256(buffer);
            return [
              file.relativePath,
              [...new Uint8Array(digest)]
                .map((byte) => byte.toString(16).padStart(2, '0'))
                .join(''),
            ];
          }),
        ),
      ),
  });
  return (
    <section className={styles.variant}>
      <h3 className={styles.variantTitle}>
        <span className={styles.variantBadge}>{title}</span> · {snapshot.name}
      </h3>
      <p className={styles.meta}>
        Revision <code>{snapshot.revisionId}</code>
        {snapshot.isTombstone ? ' · Deleted' : ''}
      </p>
      {snapshot.files.map((file) => {
        const data = decode(file.contentBase64);
        return (
          <details key={file.relativePath} className={styles.file}>
            <summary>
              <code>{file.relativePath}</code> · {data.text === null ? 'Binary' : 'Text'} ·{' '}
              {data.bytes.length} bytes{file.isExecutable ? ' · Executable' : ''}
            </summary>
            <p className={styles.meta}>
              SHA-256 <code>{hashes.data?.[file.relativePath] ?? 'Calculating...'}</code>
            </p>
            {data.text === null ? (
              <a
                className={styles.downloadLink}
                download={file.relativePath.split('/').at(-1)}
                href={`data:application/octet-stream;base64,${file.contentBase64}`}
              >
                Download binary
              </a>
            ) : (
              <pre>{data.text}</pre>
            )}
          </details>
        );
      })}
    </section>
  );
}
function ConflictDetails({
  conflict,
  csrfToken,
  onSessionExpired,
}: Props & { conflict: Conflict }) {
  const client = useQueryClient();
  const [name, setName] = useState('');
  const operation = useRef<components['schemas']['ResolveLibraryConflictRequest'] | null>(null);
  const variants = useQuery({
    queryKey: ['conflict-variants', conflict.conflictId],
    queryFn: ({ signal }) => fetchVariants(conflict, signal),
    retry: false,
  });
  const mutation = useMutation({
    mutationFn: async (resolution: number) => {
      if (!csrfToken || !variants.data)
        throw new Error('Refresh your session and variants before resolving.');
      operation.current ??= {
        operationId: newOperationId(),
        expectedBaseRevisionId: variants.data.canonical.revisionId,
        resolution,
        newSkillName: resolution === 2 ? name : null,
      };
      return resolveConflict(conflict.conflictId, operation.current, csrfToken);
    },
    onSuccess: () => {
      void client.invalidateQueries({ queryKey: ['conflicts'] });
      void client.invalidateQueries({ queryKey: ['library'] });
      void client.invalidateQueries({ queryKey: ['activity'] });
    },
  });
  useEffect(() => {
    for (const error of [variants.error, mutation.error])
      if (error instanceof ApiRequestError && error.status === 401) onSessionExpired?.();
  }, [variants.error, mutation.error, onSessionExpired]);
  const paths = new Set(
    [...(variants.data?.canonical.files ?? []), ...(variants.data?.incoming.files ?? [])].map(
      (file) => file.relativePath,
    ),
  );
  const changed = [...paths].filter((path) => {
    const canonical = variants.data?.canonical.files.find((file) => file.relativePath === path);
    const incoming = variants.data?.incoming.files.find((file) => file.relativePath === path);
    return (
      canonical?.contentBase64 !== incoming?.contentBase64 ||
      canonical?.isExecutable !== incoming?.isExecutable
    );
  });
  return (
    <article className={styles.card}>
      <h2 className={styles.cardTitle}>{variants.data?.canonical.name ?? 'Skill conflict'}</h2>
      <p className={styles.meta}>{new Date(conflict.createdAt).toLocaleString()}</p>
      {variants.isPending ? (
        <p role="status" className={styles.notice}>
          Loading both variants...
        </p>
      ) : null}
      {variants.error || mutation.error ? (
        <p role="alert" className={styles.error}>
          {describeApiError(variants.error ?? mutation.error)}
        </p>
      ) : null}
      {mutation.isError && mutation.variables !== undefined ? (
        <div role="status" className={styles.retryPanel}>
          <p>
            The previous resolution is unconfirmed. Retry that same resolution, or refresh before
            choosing another.
          </p>
          <button
            className={styles.secondaryButton}
            disabled={mutation.isPending}
            onClick={() => mutation.mutate(mutation.variables!)}
          >
            Retry resolution
          </button>
        </div>
      ) : null}
      <button
        className={styles.secondaryButton}
        disabled={variants.isFetching || mutation.isPending}
        onClick={() => {
          mutation.reset();
          operation.current = null;
          void variants.refetch();
          void client.invalidateQueries({ queryKey: ['conflicts'] });
        }}
      >
        Refresh variants
      </button>
      {variants.data ? (
        <>
          <h3 className={styles.sectionTitle}>Changed files</h3>
          {changed.length ? (
            <ul className={styles.changedFiles}>
              {changed.map((path) => (
                <li key={path}>
                  <code>{path}</code>{' '}
                  {variants.data.files.find((file) => file.relativePath === path)?.sha256 ? (
                    <details>
                      <summary>Canonical SHA-256</summary>
                      <code>
                        {variants.data.files.find((file) => file.relativePath === path)?.sha256}
                      </code>
                    </details>
                  ) : null}
                </li>
              ))}
            </ul>
          ) : (
            <p className={styles.notice}>
              File contents match. Names or deletion state may differ.
            </p>
          )}
          <div className={styles.variants}>
            <Variant title="Canonical" snapshot={variants.data.canonical} />
            <Variant title="Incoming" snapshot={variants.data.incoming} />
          </div>
          <div className={styles.actions}>
            <button
              className={styles.primaryButton}
              disabled={mutation.isPending || variants.isFetching || mutation.isError}
              onClick={() => mutation.mutate(0)}
            >
              Keep canonical
            </button>
            <button
              className={styles.primaryButton}
              disabled={mutation.isPending || variants.isFetching || mutation.isError}
              onClick={() => mutation.mutate(1)}
            >
              Use incoming
            </button>
            <label className={styles.nameField}>
              New skill name
              <input
                disabled={mutation.isPending || mutation.isError}
                value={name}
                onChange={(event) => setName(event.target.value)}
              />
            </label>
            <button
              className={styles.secondaryButton}
              disabled={
                mutation.isPending || variants.isFetching || mutation.isError || !name.trim()
              }
              onClick={() => mutation.mutate(2)}
            >
              Keep both
            </button>
          </div>
          {mutation.isPending ? (
            <p role="status" className={styles.notice}>
              Resolving conflict...
            </p>
          ) : null}
        </>
      ) : null}
    </article>
  );
}
export function ConflictPage(props: Props) {
  const { onSessionExpired } = props;
  const query = useQuery({
    queryKey: ['conflicts'],
    queryFn: ({ signal }) => fetchConflicts(signal),
    retry: false,
  });
  useEffect(() => {
    if (query.error instanceof ApiRequestError && query.error.status === 401) onSessionExpired?.();
  }, [query.error, onSessionExpired]);
  return (
    <div className={styles.page}>
      <header className={styles.header}>
        <div>
          <h1>Conflicts</h1>
          <p className={styles.subline}>Two versions of the same skill. Pick one.</p>
        </div>
        <button className={styles.secondaryButton} onClick={() => void query.refetch()}>
          Refresh
        </button>
      </header>
      {query.isPending ? (
        <p role="status" className={styles.notice}>
          Loading conflicts...
        </p>
      ) : null}
      {query.error ? (
        <p role="alert" className={styles.error}>
          {describeApiError(query.error)}
        </p>
      ) : null}
      {query.data?.conflicts.length === 0 ? (
        <p className={styles.notice}>No unresolved conflicts.</p>
      ) : null}
      {query.data?.conflicts.map((conflict) => (
        <ConflictDetails key={conflict.conflictId} conflict={conflict} {...props} />
      ))}
    </div>
  );
}
