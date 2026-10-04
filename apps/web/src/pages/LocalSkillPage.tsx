import { newOperationId } from '../api/operationId';
import { lazy, Suspense, useState, useEffect } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Link, useNavigate, useParams, useLocation } from 'react-router-dom';
import {
  fetchDeployments,
  localCommand,
  deviceOnline,
  type LocalCommand,
  type DeploymentState,
  type LocalInventory,
} from '../api/deployments';
import { fetchDevices } from '../api/devices';
import type { LibraryFileInput } from '../api/library';
import { describeApiError, ApiRequestError } from '../api/request';
import { useUnsavedChanges } from '../hooks/useUnsavedChanges';
import styles from './LocalSkillPage.module.css';
const SkillFilesEditor = lazy(() =>
  import('../components/SkillFilesEditor').then((module) => ({ default: module.SkillFilesEditor })),
);
export function LocalSkillPage({
  csrfToken,
  onSessionExpired,
}: {
  csrfToken: string | null;
  onSessionExpired?: () => void;
}) {
  const { deviceId = '', skillId = '' } = useParams();
  const location = useLocation();
  const navigationState = location.state as {
    pendingImport?: { deviceId: string; skillId: string; name: string; revisionId: string };
  } | null;
  const imported = navigationState?.pendingImport;
  const pendingImport =
    imported?.deviceId === deviceId && imported.skillId === skillId ? imported : undefined;
  const client = useQueryClient();
  const navigate = useNavigate();
  const inventory = useQuery({
    queryKey: ['deployment', deviceId],
    queryFn: ({ signal }) => fetchDeployments(deviceId, signal),
    retry: false,
    refetchInterval: 30_000,
  });
  const devices = useQuery({
    queryKey: ['devices'],
    queryFn: ({ signal }) => fetchDevices(signal),
    retry: false,
    refetchInterval: 30_000,
  });
  useEffect(() => {
    if (
      [inventory.error, devices.error].some(
        (error) => error instanceof ApiRequestError && error.status === 401,
      )
    )
      onSessionExpired?.();
  }, [inventory.error, devices.error, onSessionExpired]);
  const [files, setFiles] = useState<LibraryFileInput[] | null>(null);
  const [revision, setRevision] = useState<string | null>(null);
  const [name, setName] = useState('');
  const [dirty, setDirty] = useState(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<unknown>(null);
  const [pending, setPending] = useState<LocalCommand | null>(null);
  const [message, setMessage] = useState('');
  useUnsavedChanges(dirty);
  const reportedSkill = inventory.data?.localSkills.find((item) => item.skillId === skillId);
  const skill: LocalInventory | undefined =
    reportedSkill ??
    (pendingImport
      ? {
          skillId,
          name: pendingImport.name,
          revisionId: pendingImport.revisionId,
          kind: 'managed',
          status: 'Awaiting inventory report',
        }
      : undefined);
  const owner = devices.data?.devices.find((device) => device.deviceId === deviceId);
  const revoked = owner?.revokedAt != null || owner?.state.toLowerCase() === 'revoked';
  const online = owner !== undefined && !revoked && deviceOnline(inventory.data);
  async function execute(request: LocalCommand) {
    if (!csrfToken) {
      setError(new Error('Sign in again to access this device. Your draft remains here.'));
      return;
    }
    setBusy(true);
    setError(null);
    setPending(request);
    setMessage('');
    try {
      const result = await localCommand(deviceId, request, csrfToken);
      setPending(null);
      if (request.action === 'read' || request.action === 'edit') {
        if (!result.revisionId || !result.name || (!result.files && request.action === 'read'))
          throw new Error('The device returned incomplete skill content.');
        if (result.files) setFiles(result.files);
        setRevision(result.revisionId);
        setName(result.name);
        setDirty(false);
        setMessage(
          request.action === 'edit'
            ? 'Saved on the owning device. Deployment status may still be pending.'
            : 'Loaded from the owning device.',
        );
      } else if (request.action === 'import') {
        if (!result.skillId || !result.name || !result.revisionId || result.files != null)
          throw new Error('The device returned an invalid import response.');
        const metadata: LocalInventory = {
          skillId: result.skillId,
          name: result.name,
          revisionId: result.revisionId,
          kind: 'managed',
          status: 'available',
        };
        client.setQueryData<DeploymentState>(['deployment', deviceId], (state) =>
          state
            ? {
                ...state,
                localSkills: [
                  ...state.localSkills.filter((item) => item.skillId !== metadata.skillId),
                  metadata,
                ],
              }
            : state,
        );
        setFiles(null);
        setRevision(null);
        setDirty(false);
        navigate(`/devices/${deviceId}/local/${result.skillId}`, {
          state: {
            pendingImport: {
              deviceId,
              skillId: result.skillId,
              name: result.name,
              revisionId: result.revisionId,
            },
          },
        });
      } else {
        setMessage(
          'Promotion queued on the owning device. Check the shared library after synchronization. The machine-local original remains.',
        );
      }
      void client.invalidateQueries({ queryKey: ['deployment', deviceId] });
      if (request.action === 'promote') void client.invalidateQueries({ queryKey: ['library'] });
    } catch (failure) {
      setError(failure);
      if (failure instanceof ApiRequestError && failure.status === 401) onSessionExpired?.();
    } finally {
      setBusy(false);
    }
  }
  function command(action: string) {
    if (!online || busy || pending !== null || (action === 'edit' && !dirty)) return;
    void execute({
      operationId: newOperationId(),
      skillId,
      action,
      expectedRevisionId: revision ?? skill?.revisionId ?? null,
      ...(action === 'edit' ? { name, files } : {}),
    });
  }
  return (
    <div className={styles.page}>
      <Link className={styles.backLink} to="/devices">
        Devices
      </Link>
      <header className={styles.header}>
        <h1>{skill?.name ?? 'Machine-local skill'}</h1>
        <p className={styles.subline}>Owned by {owner?.name ?? 'this device'}.</p>
      </header>
      {devices.isError && (
        <p role="alert" className={styles.error}>
          {describeApiError(devices.error)}{' '}
          <button
            className={styles.secondaryButton}
            type="button"
            onClick={() => void devices.refetch()}
          >
            Retry device metadata
          </button>
        </p>
      )}
      {inventory.isPending && (
        <p role="status" className={styles.notice}>
          Loading metadata…
        </p>
      )}
      {inventory.isError && (
        <p role="alert" className={styles.error}>
          {describeApiError(inventory.error)}{' '}
          <button
            className={styles.secondaryButton}
            type="button"
            onClick={() => void inventory.refetch()}
          >
            Retry metadata
          </button>
        </p>
      )}
      {pendingImport && !reportedSkill && (
        <p role="status" className={styles.notice}>
          Imported on the owning device. Awaiting inventory report.{' '}
          <button
            className={styles.secondaryButton}
            type="button"
            onClick={() => void inventory.refetch()}
          >
            Refresh inventory
          </button>
        </p>
      )}
      {skill && (
        <>
          <dl className={styles.metaGrid}>
            <dt>Kind / state</dt>
            <dd>
              {skill.kind} / {skill.status}
            </dd>
            <dt>Device</dt>
            <dd>{revoked ? 'Revoked' : online ? 'Online' : 'Offline'}</dd>
            <dt>Revision</dt>
            <dd title={revision ?? skill.revisionId ?? undefined}>
              {(revision ?? skill.revisionId)?.slice(0, 8) ?? 'Unknown'}
            </dd>
          </dl>
          {!online && (
            <p className={styles.notice}>
              {revoked
                ? 'This device is revoked. Local actions are unavailable.'
                : 'Reconnect the owning device to read, import, edit or promote this skill.'}
            </p>
          )}
          <div className={styles.actions}>
            {dirty && (
              <button
                className={styles.secondaryButton}
                type="button"
                disabled={busy || pending !== null}
                onClick={() => {
                  if (window.confirm('Discard this local draft?')) {
                    setFiles(null);
                    setRevision(null);
                    setDirty(false);
                  }
                }}
              >
                Discard draft
              </button>
            )}
            {skill.kind === 'managed' ? (
              <button
                className={styles.primaryButton}
                type="button"
                disabled={!online || busy || dirty || pending !== null}
                onClick={() => command('read')}
              >
                Read / edit on owning device
              </button>
            ) : skill.kind === 'unmanaged' ? (
              <button
                className={styles.primaryButton}
                type="button"
                disabled={!online || busy || !skill.revisionId || pending !== null}
                onClick={() => command('import')}
              >
                Import original into managed local skills
              </button>
            ) : (
              <p className={styles.notice}>Plugin and system skills cannot be edited here.</p>
            )}
            {skill.kind === 'managed' && (
              <button
                className={styles.secondaryButton}
                type="button"
                disabled={!online || busy || dirty || !skill.revisionId || pending !== null}
                onClick={() => command('promote')}
              >
                Promote to shared library
              </button>
            )}
          </div>
        </>
      )}
      {!inventory.isPending && inventory.data && !skill && (
        <p className={styles.notice}>This skill is absent from the device inventory.</p>
      )}
      {error != null && (
        <p role="alert" className={styles.error}>
          {describeApiError(error)}{' '}
          {pending && (
            <button
              className={styles.secondaryButton}
              type="button"
              disabled={busy || !online}
              onClick={() => void execute(pending)}
            >
              Retry same action
            </button>
          )}{' '}
          <button
            className={styles.secondaryButton}
            type="button"
            disabled={busy}
            onClick={() => {
              setPending(null);
              setError(null);
              void inventory.refetch();
            }}
          >
            Reload metadata
          </button>
        </p>
      )}
      {revision && skill?.revisionId && revision !== skill.revisionId && (
        <p role="status" className={styles.notice}>
          The device reports a different revision. Your draft remains here. Save will check the
          loaded revision; discard your changes and read again to load the device copy.
        </p>
      )}
      {message && (
        <p role="status" className={styles.notice}>
          {message}
        </p>
      )}
      {busy && (
        <p role="status" className={styles.notice}>
          Waiting for the owning device…
        </p>
      )}
      {files && (
        <section className={styles.editorCard}>
          <label className={styles.nameField}>
            Name
            <input
              value={name}
              disabled={busy || pending !== null}
              onChange={(event) => {
                setName(event.target.value);
                setDirty(true);
              }}
            />
          </label>
          <Suspense fallback={<p>Loading editor…</p>}>
            <SkillFilesEditor
              editSessionKey={`${deviceId}:${skillId}:${revision}`}
              files={files}
              onChange={(next) => {
                setFiles(next);
                setDirty(true);
              }}
              readOnly={busy || pending !== null}
              onSave={() => command('edit')}
              saving={busy}
            />
          </Suspense>
          <button
            className={styles.primaryButton}
            type="button"
            disabled={!online || busy || !dirty || pending !== null}
            onClick={() => command('edit')}
          >
            Save on owning device
          </button>
        </section>
      )}
    </div>
  );
}
