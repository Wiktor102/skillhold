import { useQuery } from '@tanstack/react-query';
import { useEffect } from 'react';
import { Link } from 'react-router-dom';
import { fetchActivity } from '../api/activity';
import { ApiRequestError, describeApiError } from '../api/request';
import styles from './ActivityPage.module.css';
export function ActivityPage({
  onSessionExpired,
}: {
  csrfToken: string | null;
  onSessionExpired?: () => void;
}) {
  const query = useQuery({
    queryKey: ['activity'],
    queryFn: ({ signal }) => fetchActivity(signal),
    retry: false,
  });
  useEffect(() => {
    if (query.error instanceof ApiRequestError && query.error.status === 401) onSessionExpired?.();
  }, [query.error, onSessionExpired]);
  const names = new Map(query.data?.library.skills.map((skill) => [skill.skillId, skill.name]));
  const localNames = new Map(
    query.data?.deployments.flatMap(({ device, state }) =>
      state.localSkills.map((skill) => [`${device.deviceId}/${skill.skillId}`, skill.name]),
    ),
  );
  const entries = [
    ...(query.data?.changes.changes ?? []).map((change) => ({
      ...change,
      local: false,
      sourceDeviceId: String(change.source).startsWith('device:')
        ? String(change.source).slice(7)
        : null,
      sourceLabel: String(change.source),
    })),
    ...(query.data?.localActivity.activities ?? []).map((change) => ({
      ...change,
      local: true,
      kind: 'Local edit',
      sourceLabel: 'Source device',
    })),
  ].sort((a, b) => Date.parse(b.committedAt) - Date.parse(a.committedAt));
  const groups = new Map<string, typeof entries>();
  for (const change of entries) {
    const day = new Date(change.committedAt).toLocaleDateString();
    groups.set(day, [...(groups.get(day) ?? []), change]);
  }
  return (
    <div className={styles.page}>
      <header className={styles.header}>
        <div>
          <h1>Activity</h1>
          <p className={styles.subline}>Recent changes and what each computer has.</p>
        </div>
        <button className={styles.refreshButton} onClick={() => void query.refetch()}>
          Refresh
        </button>
      </header>
      {query.isPending ? (
        <p role="status" className={styles.notice}>
          Loading activity...
        </p>
      ) : null}
      {query.error ? (
        <p role="alert" className={styles.error}>
          {describeApiError(query.error)}
        </p>
      ) : null}
      {query.data && groups.size === 0 ? (
        <p className={styles.notice}>
          No changes yet. <Link to="/library">Open library</Link>
        </p>
      ) : null}
      {[...groups].map(([day, changes]) => (
        <section key={day} className={styles.dayGroup} aria-label={day}>
          <h2 className={styles.dayHeading}>{day}</h2>
          <ul className={styles.list}>
            {changes.map((change) => (
              <li key={change.eventId} className={styles.entry}>
                <div className={styles.entryTop}>
                  <Link
                    className={styles.entryLink}
                    to={
                      change.local
                        ? `/devices/${change.sourceDeviceId}/local/${change.skillId}`
                        : `/skills/${change.skillId}`
                    }
                  >
                    {change.local
                      ? (localNames.get(`${change.sourceDeviceId}/${change.skillId}`) ??
                        'Local skill')
                      : (names.get(change.skillId) ?? 'Deleted skill')}
                  </Link>
                  <span className={styles.kindChip}>{change.kind}</span>
                </div>
                <small className={styles.entryMeta}>
                  {new Date(change.committedAt).toLocaleTimeString()} ·{' '}
                  {change.sourceDeviceId
                    ? (query.data?.devices.devices.find(
                        (device) => device.deviceId === change.sourceDeviceId,
                      )?.name ?? 'Source device')
                    : change.sourceLabel}
                </small>
                <details className={styles.revision}>
                  <summary>Revision details</summary>
                  <p>
                    Saved revision <code>{change.revisionId}</code>
                  </p>
                </details>
              </li>
            ))}
          </ul>
        </section>
      ))}
      <section className={styles.delivery} aria-label="Current delivery">
        <h2 className={styles.dayHeading}>Current delivery</h2>
        {query.data?.deployments.length === 0 ? (
          <p className={styles.notice}>No enrolled devices.</p>
        ) : null}
        {query.data?.deployments.map(({ device, state }) => (
          <section className={styles.deviceCard} key={device.deviceId}>
            <h3 className={styles.deviceName}>
              {device.name} <span className={styles.deviceState}>{device.state}</span>
            </h3>
            {state.desired.length === 0 ? (
              <p className={styles.notice}>No target selections.</p>
            ) : null}
            {state.desired.map((selection) => {
              const observed = state.observed.find(
                (item) =>
                  item.skillId === selection.skillId && item.targetId === selection.targetId,
              );
              const skill = query.data.library.skills.find(
                (item) => item.skillId === selection.skillId,
              );
              return (
                <div
                  key={`${selection.targetId}-${selection.skillId}`}
                  className={styles.selection}
                >
                  <p className={styles.selectionTitle}>
                    {names.get(selection.skillId) ?? 'Local skill'}
                    <span className={styles.kindChip}>{selection.targetId}</span>
                    <span
                      className={`${styles.statusChip} ${selection.enabled ? styles.statusOn : styles.statusOff}`}
                    >
                      {selection.enabled ? 'Enabled' : 'Disabled'}
                    </span>
                  </p>
                  <p className={styles.selectionStatus}>
                    Reported status:{' '}
                    <span className={styles.statusChip}>
                      {observed?.status ?? 'Awaiting report'}
                    </span>
                    {observed?.errorCode ? ` · ${observed.errorCode}` : ''}
                  </p>
                  <small className={styles.entryMeta}>
                    Desired revision{' '}
                    {selection.scope === 'shared'
                      ? (skill?.revisionId ?? 'Unavailable')
                      : 'Owned by device'}
                    <br />
                    Applied revision {observed?.appliedRevisionId ?? 'None reported'}
                  </small>
                </div>
              );
            })}
          </section>
        ))}
      </section>
    </div>
  );
}
