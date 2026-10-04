import { useQuery } from '@tanstack/react-query';
import { useEffect } from 'react';
import { Link } from 'react-router-dom';
import { fetchSettings } from '../api/activity';
import { ApiRequestError, describeApiError } from '../api/request';
import styles from './SettingsPage.module.css';
export function SettingsPage({
  sessionExpiresAt,
  onLogout,
  isLoggingOut,
  onSessionExpired,
}: {
  csrfToken: string | null;
  sessionExpiresAt?: string | null;
  onLogout?: () => void;
  isLoggingOut?: boolean;
  onSessionExpired?: () => void;
}) {
  const query = useQuery({
    queryKey: ['settings'],
    queryFn: ({ signal }) => fetchSettings(signal),
    retry: false,
  });
  useEffect(() => {
    if (query.error instanceof ApiRequestError && query.error.status === 401) onSessionExpired?.();
  }, [query.error, onSessionExpired]);
  return (
    <div className={styles.page}>
      <header className={styles.header}>
        <div>
          <h1>Settings</h1>
          <p className={styles.subline}>Session, computers, and server status.</p>
        </div>
      </header>
      <section className={styles.card}>
        <h2>Owner session</h2>
        <p>
          Expires{' '}
          {sessionExpiresAt
            ? new Date(sessionExpiresAt).toLocaleString()
            : 'when the server session ends'}
        </p>
        <button
          className={styles.secondaryButton}
          disabled={!onLogout || isLoggingOut}
          onClick={onLogout}
        >
          {isLoggingOut ? 'Signing out...' : 'Sign out'}
        </button>
      </section>
      <section className={styles.card}>
        <h2>Devices and targets</h2>
        <Link className={styles.inlineLink} to="/devices">
          Configure selections and inspect target paths
        </Link>
        <p>Target paths live in the owning computer's configuration.</p>
        <p>Local skills stay on their computer until promoted.</p>
      </section>
      {query.isPending ? (
        <p role="status" className={styles.notice}>
          Loading server settings...
        </p>
      ) : null}
      {query.error ? (
        <p role="alert" className={styles.error}>
          {describeApiError(query.error)}{' '}
          <button className={styles.secondaryButton} onClick={() => void query.refetch()}>
            Try again
          </button>
        </p>
      ) : null}
      {query.data ? (
        <>
          <section className={styles.card}>
            <h2>Server</h2>
            <p>Version {query.data[0].serverVersion}</p>
            <p>Client update controls will be available in a later release.</p>
          </section>
          <section className={styles.card}>
            <h2>Library watcher</h2>
            <p>
              <span className={styles.statusChip}>{query.data[1].state}</span>
            </p>
            {query.data[1].message ? <p>{query.data[1].message}</p> : null}
            <p>
              Last valid scan{' '}
              {query.data[1].lastValidScanAt
                ? new Date(query.data[1].lastValidScanAt).toLocaleString()
                : 'None reported'}
            </p>
            {query.data[1].issues.map((issue, index) => (
              <p role="alert" className={styles.error} key={`${issue.code}-${index}`}>
                {issue.relativePath ? `${issue.relativePath}: ` : ''}
                {issue.message}
              </p>
            ))}
          </section>
        </>
      ) : null}
    </div>
  );
}
