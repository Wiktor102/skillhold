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
        <h1>Activity</h1>
        <button onClick={() => void query.refetch()}>Refresh</button>
      </header>
      {query.isPending ? <p role="status">Loading activity...</p> : null}
      {query.error ? <p role="alert">{describeApiError(query.error)}</p> : null}
      {query.data && groups.size === 0 ? (
        <p>
          No changes yet. <Link to="/library">Open library</Link>
        </p>
      ) : null}
      {[...groups].map(([day, changes]) => (
        <section key={day}>
          <h2>{day}</h2>
          <ul className={styles.list}>
            {changes.map((change) => (
              <li key={change.eventId}>
                <Link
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
                <span>{change.kind}</span>
                <small>
                  {new Date(change.committedAt).toLocaleTimeString()} ·{' '}
                  {change.sourceDeviceId
                    ? (query.data?.devices.devices.find(
                        (device) => device.deviceId === change.sourceDeviceId,
                      )?.name ?? 'Source device')
                    : change.sourceLabel}
                </small>
                <details>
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
      <section>
        <h2>Current delivery</h2>
        {query.data?.deployments.length === 0 ? <p>No enrolled devices.</p> : null}
        {query.data?.deployments.map(({ device, state }) => (
          <section className={styles.row} key={device.deviceId}>
            <h3>
              {device.name} · {device.state}
            </h3>
            {state.desired.length === 0 ? <p>No target selections.</p> : null}
            {state.desired.map((selection) => {
              const observed = state.observed.find(
                (item) =>
                  item.skillId === selection.skillId && item.targetId === selection.targetId,
              );
              const skill = query.data.library.skills.find(
                (item) => item.skillId === selection.skillId,
              );
              return (
                <div key={`${selection.targetId}-${selection.skillId}`}>
                  <p>
                    {names.get(selection.skillId) ?? 'Local skill'} · {selection.targetId} ·{' '}
                    {selection.enabled ? 'Enabled' : 'Disabled'}
                  </p>
                  <p>
                    Reported status: {observed?.status ?? 'Awaiting report'}
                    {observed?.errorCode ? ` · ${observed.errorCode}` : ''}
                  </p>
                  <small>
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
