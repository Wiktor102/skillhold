import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useEffect, useRef, useState } from 'react';
import type { DeviceSummary } from '../api/devices';
import { ApiRequestError, describeApiError } from '../api/request';
import { newOperationId } from '../api/operationId';
import {
  cancelUpdate,
  createUpdates,
  fetchReleases,
  fetchUpdates,
  type CreateUpdates,
  type UpdateJob,
  type UpdateJobs,
} from '../api/updates';
import { terminalStates, updateEligibility } from '../api/updateEligibility';
import styles from '../pages/DevicesPage.module.css';

function jobDetail(job: UpdateJob): string {
  if (job.state === 'queued') return 'Queued. Starts when the client connects.';
  if (job.state === 'healthy')
    return `Healthy${job.observedVersion ? ` · reported ${job.observedVersion}` : ''}`;
  if (job.state === 'rolled-back')
    return `Rolled back${job.observedVersion ? ` · restored ${job.observedVersion}` : ''}`;
  return job.state.replaceAll('-', ' ');
}
export function ClientUpdates({
  devices,
  csrfToken,
  onSessionExpired,
}: {
  devices: DeviceSummary[];
  csrfToken: string | null;
  onSessionExpired?: () => void;
}) {
  const client = useQueryClient();
  const releases = useQuery({
    queryKey: ['releases'],
    queryFn: ({ signal }) => fetchReleases(signal),
    staleTime: 60_000,
    retry: false,
  });
  const updates = useQuery({
    queryKey: ['updates'],
    queryFn: ({ signal }) => fetchUpdates(signal),
    refetchInterval: 5_000,
    retry: false,
  });
  const [releaseId, setReleaseId] = useState('');
  const [selected, setSelected] = useState<string[]>([]);
  const request = useRef<CreateUpdates | null>(null);
  const submitting = useRef(false);
  const release = releases.data?.releases.find((item) => item.releaseId === releaseId);
  const jobs = updates.data?.jobs ?? [];
  const ready = releases.isSuccess && updates.isSuccess;
  const eligibleIds = selected.filter((id) =>
    devices.some(
      (device) => device.deviceId === id && updateEligibility(device, release, jobs) === null,
    ),
  );
  const expire = (error: unknown) => {
    if (error instanceof ApiRequestError && error.status === 401) onSessionExpired?.();
  };
  const mutation = useMutation({
    mutationFn: (body: CreateUpdates) => {
      if (!csrfToken)
        throw new Error('Refresh the page and sign in again before updating clients.');
      return createUpdates(body, csrfToken);
    },
    onError: expire,
    onSuccess: (result) => {
      client.setQueryData(['updates'], (previous: UpdateJobs | undefined) => ({
        jobs: [
          ...(previous?.jobs ?? []).filter(
            (job) => !result.jobs.some((next) => next.jobId === job.jobId),
          ),
          ...result.jobs,
        ],
      }));
      request.current = null;
      setSelected([]);
      void client.invalidateQueries({ queryKey: ['devices'] });
    },
    onSettled: () => {
      submitting.current = false;
    },
  });
  const cancel = useMutation({
    mutationFn: (id: string) => {
      if (!csrfToken) throw new Error('Refresh the page and sign in again.');
      return cancelUpdate(id, csrfToken);
    },
    onError: expire,
    onSuccess: () => {
      void client.invalidateQueries({ queryKey: ['updates'] });
    },
  });
  useEffect(() => {
    if (
      (releases.error instanceof ApiRequestError && releases.error.status === 401) ||
      (updates.error instanceof ApiRequestError && updates.error.status === 401)
    )
      onSessionExpired?.();
  }, [releases.error, updates.error, onSessionExpired]);
  const changeSelection = (id: string) => {
    request.current = null;
    mutation.reset();
    setSelected((current) =>
      current.includes(id) ? current.filter((item) => item !== id) : [...current, id],
    );
  };
  function submit() {
    if (submitting.current || !ready || !release || eligibleIds.length === 0) return;
    submitting.current = true;
    request.current ??= {
      operationId: newOperationId(),
      releaseId: release.releaseId,
      deviceIds: [...eligibleIds].sort(),
    };
    mutation.mutate(request.current);
  }
  return (
    <section className={styles.section} aria-labelledby="client-updates-heading">
      <div className={styles.sectionHeading}>
        <h2 id="client-updates-heading">Client updates</h2>
      </div>
      <div className={styles.card}>
        <p>
          Choose a trusted release and computers to update. Offline computers keep their queued job.
        </p>
        {releases.isPending || updates.isPending ? (
          <p role="status">Loading releases and update jobs…</p>
        ) : null}
        {releases.isError || updates.isError ? (
          <div role="alert">
            <p>{describeApiError(releases.error ?? updates.error)}</p>
            <button
              className={styles.secondaryButton}
              onClick={() => {
                void releases.refetch();
                void updates.refetch();
              }}
            >
              Reload updates
            </button>
          </div>
        ) : null}
        {releases.data?.unavailableReason ? (
          <p role="status">{releases.data.unavailableReason}</p>
        ) : null}
        {releases.isSuccess && releases.data.releases.length === 0 ? (
          <p>No trusted releases available. Configure the signed release catalog on the server.</p>
        ) : null}
        <label className={styles.updateRelease}>
          Trusted release
          <select
            value={releaseId}
            disabled={!ready || mutation.isPending}
            onChange={(event) => {
              setReleaseId(event.target.value);
              setSelected([]);
              request.current = null;
              mutation.reset();
            }}
          >
            <option value="">Choose a release</option>
            {releases.data?.releases.map((item) => (
              <option key={item.releaseId} value={item.releaseId}>
                {item.version} · key {item.trustKeyId.slice(0, 12)}
              </option>
            ))}
          </select>
        </label>
        {release ? (
          <details className={styles.updateReleaseDetails}>
            <summary>Release details</summary>
            <p>
              Compatible protocol {release.protocolMinimum}–{release.protocolMaximum}
            </p>
            <p>
              Signing key <code>{release.trustKeyId}</code>
            </p>
          </details>
        ) : null}
        <ul className={styles.updateDevices}>
          {devices.map((device) => {
            const reason = updateEligibility(device, release, jobs);
            return (
              <li key={device.deviceId}>
                <label>
                  <input
                    type="checkbox"
                    checked={eligibleIds.includes(device.deviceId)}
                    disabled={!ready || reason !== null || mutation.isPending}
                    onChange={() => changeSelection(device.deviceId)}
                  />{' '}
                  <span>
                    {device.name} · current {device.agentVersion}
                    <small>{reason ?? `Ready for ${release?.version}`}</small>
                  </span>
                </label>
              </li>
            );
          })}
        </ul>
        {mutation.isError ? (
          <p className={styles.actionError} role="alert">
            {describeApiError(mutation.error)} Retry the same selection to check or reuse the
            original job.
          </p>
        ) : null}
        {cancel.isError ? (
          <p className={styles.actionError} role="alert">
            {describeApiError(cancel.error)}
          </p>
        ) : null}
        <div className={styles.cardActions}>
          <button
            type="button"
            className={styles.primaryButton}
            disabled={!ready || eligibleIds.length === 0 || mutation.isPending || !csrfToken}
            onClick={submit}
          >
            {mutation.isPending ? 'Queueing updates…' : 'Update selected devices'}
          </button>
        </div>
      </div>
      {jobs.length > 0 ? (
        <div className={styles.cards} aria-label="Update jobs">
          {jobs.map((job) => (
            <article className={styles.card} key={job.jobId}>
              <h3>
                {devices.find((device) => device.deviceId === job.deviceId)?.name ??
                  'Removed device'}{' '}
                · target {job.version}
              </h3>
              <p role="status">{jobDetail(job)}</p>
              {job.localHealthy && !terminalStates.has(job.state) ? (
                <p>Client is locally healthy. Waiting for server acknowledgement.</p>
              ) : null}
              {job.errorCode ? (
                <p className={styles.actionError}>
                  Update error: {job.errorCode}. Check the client diagnostics before retrying.
                </p>
              ) : null}
              {job.state === 'queued' ? (
                <button
                  className={styles.secondaryButton}
                  disabled={cancel.isPending || !csrfToken}
                  onClick={() => cancel.mutate(job.jobId)}
                >
                  Cancel queued update
                </button>
              ) : null}
            </article>
          ))}
        </div>
      ) : null}
    </section>
  );
}
