import { newOperationId } from '../api/operationId';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useEffect, useState } from 'react';
import { Link } from 'react-router-dom';
import type { components } from '@skillhold/api-client';
import {
  fetchDeployments,
  setDeployment,
  deviceOnline,
  type DeploymentRequest,
} from '../api/deployments';
import { requestJson, describeApiError, ApiRequestError } from '../api/request';
import styles from './DeviceDeployments.module.css';
type Change = { target: string; skill: string; request: DeploymentRequest };
export function DeviceDeployments({
  deviceId,
  csrfToken,
  revoked,
  onSessionExpired,
}: {
  deviceId: string;
  csrfToken: string | null;
  revoked: boolean;
  onSessionExpired?: () => void;
}) {
  const client = useQueryClient();
  const [retry, setRetry] = useState<Change | null>(null);
  const inventory = useQuery({
    queryKey: ['deployment', deviceId],
    queryFn: ({ signal }) => fetchDeployments(deviceId, signal),
    retry: false,
    refetchInterval: 30_000,
  });
  const library = useQuery({
    queryKey: ['library'],
    queryFn: ({ signal }) =>
      requestJson('/api/library/skills', 'loading shared skills', { signal }, (value) => {
        const result = value as components['schemas']['LibraryListResponse'];
        if (!Array.isArray(result.skills))
          throw new Error('The server returned an invalid shared library response.');
        return result;
      }),
    retry: false,
  });
  const mutation = useMutation({
    mutationFn: (change: Change) => {
      if (!csrfToken) throw new Error('Sign in again before changing selections.');
      return setDeployment(deviceId, change.target, change.skill, change.request, csrfToken);
    },
    onSuccess: async () => {
      // Keep selections disabled until their next expected operation is loaded.
      await client.invalidateQueries({ queryKey: ['deployment', deviceId] });
      setRetry(null);
    },
    onError: (error) => {
      if (error instanceof ApiRequestError && error.status === 401) onSessionExpired?.();
    },
  });
  useEffect(() => {
    if (
      [inventory.error, library.error].some(
        (error) => error instanceof ApiRequestError && error.status === 401,
      )
    )
      onSessionExpired?.();
  }, [inventory.error, library.error, onSessionExpired]);
  if (inventory.isPending || library.isPending)
    return (
      <p role="status" className={styles.notice}>
        Loading target inventory…
      </p>
    );
  if (inventory.isError || library.isError)
    return (
      <div role="alert" className={styles.error}>
        {describeApiError(inventory.error ?? library.error)}{' '}
        <button
          className={styles.secondaryButton}
          type="button"
          onClick={() => {
            void inventory.refetch();
            void library.refetch();
          }}
        >
          Retry inventory
        </button>
      </div>
    );
  const state = inventory.data;
  const skills = [
    ...library.data.skills.filter((s) => !s.isDeleted).map((s) => ({ ...s, scope: 'shared' })),
    ...state.localSkills
      .filter((s) => s.kind === 'managed')
      .map((s) => ({ ...s, scope: 'local-only' })),
  ];
  return (
    <section className={styles.panel} aria-label="Target selections">
      <p className={styles.meta}>
        {revoked ? 'Revoked' : deviceOnline(state) ? 'Online' : 'Offline'} ·{' '}
        {state.lastReportedAt
          ? `Inventory reported ${new Date(state.lastReportedAt).toLocaleString()}`
          : 'No inventory reported'}
      </p>
      {mutation.isError && (
        <p role="alert" className={styles.error}>
          {describeApiError(mutation.error)}{' '}
          {retry && (
            <button
              className={styles.secondaryButton}
              type="button"
              disabled={mutation.isPending}
              onClick={() => mutation.mutate(retry)}
            >
              Retry selection
            </button>
          )}{' '}
          <button
            className={styles.secondaryButton}
            type="button"
            onClick={() => {
              setRetry(null);
              mutation.reset();
              void inventory.refetch();
            }}
          >
            Reload selection
          </button>
        </p>
      )}
      {state.targets.length === 0 && <p className={styles.notice}>No target inventory yet.</p>}
      {state.targets.map((target) => (
        <fieldset className={styles.target} key={target.targetId}>
          <legend className={styles.targetLegend}>
            {target.targetId} <span className={styles.availability}>{target.availability}</span>
          </legend>
          {target.constraint && <p className={styles.meta}>{target.constraint}</p>}
          {target.coupledTargetIds.length > 0 && (
            <p className={styles.meta}>
              Shares a directory with {target.coupledTargetIds.join(', ')}. Selections must agree.
            </p>
          )}
          <details className={styles.paths}>
            <summary>Target paths</summary>
            <p>
              Managed deployment: <code className={styles.pathChip}>{target.deploymentRoot}</code>
            </p>
            <ul>
              {target.discoveryRoots.map((root) => (
                <li key={root}>
                  <code className={styles.pathChip}>{root}</code>
                </li>
              ))}
            </ul>
            <p>Live reload: {target.reloadVerified ? 'Verified' : 'Unverified'}</p>
          </details>
          {skills.map((skill) => {
            const desired = state.desired.find(
              (s) => s.targetId === target.targetId && s.skillId === skill.skillId,
            );
            const observed = state.observed.find(
              (s) => s.targetId === target.targetId && s.skillId === skill.skillId,
            );
            return (
              <div className={styles.row} key={skill.skillId}>
                <label>
                  <input
                    type="checkbox"
                    checked={desired?.enabled ?? false}
                    disabled={
                      revoked ||
                      mutation.isPending ||
                      retry !== null ||
                      (!desired?.enabled && target.availability !== 'available')
                    }
                    onChange={(event) => {
                      const change = {
                        target: target.targetId,
                        skill: skill.skillId,
                        request: {
                          operationId: newOperationId(),
                          expectedOperationId: desired?.operationId ?? null,
                          enabled: event.target.checked,
                          scope: skill.scope,
                          mode: desired?.mode ?? 'auto',
                        },
                      };
                      setRetry(change);
                      mutation.mutate(change);
                    }}
                  />{' '}
                  {skill.name}
                </label>
                <Link
                  className={styles.scopeLink}
                  to={
                    skill.scope === 'shared'
                      ? `/skills/${skill.skillId}`
                      : `/devices/${deviceId}/local/${skill.skillId}`
                  }
                >
                  {skill.scope === 'shared' ? 'Shared' : 'Machine-local'}
                </Link>
                <small className={styles.revisions}>
                  Desired{' '}
                  <span title={skill.revisionId ?? undefined}>
                    {skill.revisionId?.slice(0, 8) ?? 'unknown'}
                  </span>{' '}
                  · Local{' '}
                  <span title={observed?.localRevisionId ?? undefined}>
                    {observed?.localRevisionId?.slice(0, 8) ?? 'none'}
                  </span>{' '}
                  · Applied{' '}
                  <span title={observed?.appliedRevisionId ?? undefined}>
                    {observed?.appliedRevisionId?.slice(0, 8) ?? 'none'}
                  </span>{' '}
                  · {observed?.status ?? 'Unselected'}
                  {observed?.errorCode ? ` · ${observed.errorCode}` : ''}
                </small>
              </div>
            );
          })}
          <p className={styles.meta}>Unchecking removes the skill from this target.</p>
        </fieldset>
      ))}
      <h4 className={styles.inventoryHeading}>Machine-local inventory</h4>
      {state.localSkills.length === 0 && (
        <p className={styles.notice}>No machine-local skills reported.</p>
      )}
      {state.localSkills.map((skill) => (
        <div className={styles.row} key={skill.skillId}>
          <span className={styles.localName}>
            {skill.name} · {skill.kind} · {skill.status}
          </span>
          <Link className={styles.scopeLink} to={`/devices/${deviceId}/local/${skill.skillId}`}>
            Inspect metadata
          </Link>
        </div>
      ))}
    </section>
  );
}
