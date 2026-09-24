import { useQuery } from '@tanstack/react-query';
import { BOOTSTRAP_ENDPOINT, describeBootstrapError, fetchBootstrap } from '../api/bootstrap';
import type { BootstrapResponse } from '@skills-sync/api-client';
import styles from './LibraryPage.module.css';

function BootstrapLoading() {
  return (
    <section className={styles.statePanel} aria-busy="true" aria-live="polite" role="status">
      <div className={styles.stateHeading}>
        <span className={`${styles.statusDot} ${styles.statusDotLoading}`} aria-hidden="true" />
        <h2>Checking server bootstrap</h2>
      </div>
      <p className={styles.stateCopy}>Waiting for a response from {BOOTSTRAP_ENDPOINT}.</p>
    </section>
  );
}

function BootstrapError({ error, onRetry }: { error: unknown; onRetry: () => void }) {
  return (
    <section className={`${styles.statePanel} ${styles.statePanelError}`} role="alert">
      <div className={styles.stateHeading}>
        <span className={`${styles.statusDot} ${styles.statusDotError}`} aria-hidden="true" />
        <h2>Bootstrap unavailable</h2>
      </div>
      <p className={styles.stateCopy}>{describeBootstrapError(error)}</p>
      <div className={styles.stateActions}>
        <code>{BOOTSTRAP_ENDPOINT}</code>
        <button className={styles.secondaryButton} type="button" onClick={onRetry}>
          Try again
        </button>
      </div>
    </section>
  );
}

function ProtocolValue({ bootstrap }: { bootstrap: BootstrapResponse }) {
  const { minimum, maximum, preferred } = bootstrap.protocol;
  const preferredInRange = preferred >= minimum && preferred <= maximum;

  return (
    <div className={styles.protocolValue}>
      <span>
        {minimum} to {maximum}
      </span>
      <span className={preferredInRange ? styles.protocolNote : styles.protocolWarning}>
        preferred {preferred}
        {!preferredInRange && ' (outside range)'}
      </span>
    </div>
  );
}

function BootstrapDetails({
  bootstrap,
  onRefresh,
}: {
  bootstrap: BootstrapResponse;
  onRefresh: () => void;
}) {
  return (
    <>
      <section className={styles.detailsPanel} aria-labelledby="bootstrap-heading">
        <div className={styles.panelHeading}>
          <div>
            <h2 id="bootstrap-heading">Server connection</h2>
            <div className={`${styles.statusLine} ${styles.statusLineSuccess}`}>
              <span className={styles.statusDot} aria-hidden="true" />
              Bootstrap response received
            </div>
          </div>
          <button className={styles.secondaryButton} type="button" onClick={onRefresh}>
            Refresh
          </button>
        </div>

        <dl className={styles.detailList}>
          <div className={styles.detailRow}>
            <dt>Endpoint</dt>
            <dd>
              <code>{BOOTSTRAP_ENDPOINT}</code>
            </dd>
          </div>
          <div className={styles.detailRow}>
            <dt>Server version</dt>
            <dd>
              <code>{bootstrap.serverVersion}</code>
            </dd>
          </div>
          <div className={styles.detailRow}>
            <dt>Protocol range</dt>
            <dd>
              <ProtocolValue bootstrap={bootstrap} />
            </dd>
          </div>
          <div className={styles.detailRow}>
            <dt>Capabilities</dt>
            <dd>{bootstrap.capabilities.length}</dd>
          </div>
        </dl>

        <div className={styles.capabilities}>
          <h3>Reported capabilities</h3>
          {bootstrap.capabilities.length > 0 ? (
            <ul>
              {bootstrap.capabilities.map((capability) => (
                <li key={capability}>
                  <code>{capability}</code>
                </li>
              ))}
            </ul>
          ) : (
            <p className={styles.muted}>The server did not report any capabilities.</p>
          )}
        </div>
      </section>

      <section className={styles.emptyPanel} aria-labelledby="library-heading">
        <div className={styles.emptyRule} aria-hidden="true" />
        <h2 id="library-heading">Library API is ready</h2>
        <p>
          Canonical revisions, imports, exports, history and conflicts are available through the
          authenticated API. The browser library and editor arrive in a later phase.
        </p>
      </section>
    </>
  );
}

export function LibraryPage() {
  const bootstrapQuery = useQuery({
    queryKey: ['bootstrap'],
    queryFn: ({ signal }) => fetchBootstrap(signal),
    refetchOnWindowFocus: false,
    retry: false,
  });

  return (
    <div className={styles.page}>
      <header className={styles.pageHeader}>
        <div>
          <h1>Library</h1>
          <p>Shared skill inventory from the server.</p>
        </div>
      </header>

      {bootstrapQuery.isPending && <BootstrapLoading />}
      {bootstrapQuery.isError && (
        <BootstrapError
          error={bootstrapQuery.error}
          onRetry={() => void bootstrapQuery.refetch()}
        />
      )}
      {bootstrapQuery.isSuccess && (
        <BootstrapDetails
          bootstrap={bootstrapQuery.data}
          onRefresh={() => void bootstrapQuery.refetch()}
        />
      )}
    </div>
  );
}
