import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useEffect, type ReactNode } from 'react';
import {
  approvePairing,
  fetchDevices,
  rejectPairing,
  revokeDevice,
  type DeviceListResponse,
  type DeviceSummary,
  type PendingPairingSummary,
} from '../api/devices';
import { ApiRequestError, describeApiError } from '../api/request';
import styles from './DevicesPage.module.css';
import { DeviceDeployments } from '../components/DeviceDeployments';
import { ClientUpdates } from '../components/ClientUpdates';
import { InstallInstructions } from '../components/InstallInstructions';

const devicesQueryKey = ['devices'] as const;

type DevicesPageProps = {
  csrfToken: string | null;
  onSessionExpired?: () => void;
};

type DeviceAction =
  { type: 'approve'; id: string } | { type: 'reject'; id: string } | { type: 'revoke'; id: string };

const dateFormatter = new Intl.DateTimeFormat(undefined, {
  dateStyle: 'medium',
  timeStyle: 'short',
});

function formatDate(value: string | null): string {
  if (value === null) {
    return 'Never';
  }

  const date = new Date(value);
  return Number.isNaN(date.getTime()) ? value : dateFormatter.format(date);
}

function isUnauthorized(error: unknown): boolean {
  return error instanceof ApiRequestError && error.status === 401;
}

function LoadingState() {
  return (
    <section className={styles.statePanel} aria-busy="true" aria-live="polite" role="status">
      <h2>Loading devices</h2>
      <p>Checking enrolled devices and pending pairings on the server.</p>
    </section>
  );
}

function ErrorState({ error, onRetry }: { error: unknown; onRetry: () => void }) {
  return (
    <section className={`${styles.statePanel} ${styles.statePanelError}`} role="alert">
      <h2>Devices unavailable</h2>
      <p>{describeApiError(error)}</p>
      <div className={styles.stateActions}>
        <button className={styles.secondaryButton} type="button" onClick={onRetry}>
          Try again
        </button>
      </div>
    </section>
  );
}

function Detail({ label, children }: { label: string; children: ReactNode }) {
  return (
    <div className={styles.detail}>
      <dt>{label}</dt>
      <dd>{children}</dd>
    </div>
  );
}

function Capabilities({ capabilities }: { capabilities: string[] }) {
  if (capabilities.length === 0) {
    return null;
  }

  return (
    <ul className={styles.capabilities} aria-label="Capabilities">
      {capabilities.map((capability) => (
        <li key={capability}>{capability}</li>
      ))}
    </ul>
  );
}

function PairingCard({
  pairing,
  action,
  onAction,
}: {
  pairing: PendingPairingSummary;
  action: DeviceAction | undefined;
  onAction: (nextAction: DeviceAction) => void;
}) {
  const approvePending = action?.type === 'approve' && action.id === pairing.pairingId;
  const rejectPending = action?.type === 'reject' && action.id === pairing.pairingId;
  const busy = approvePending || rejectPending;

  return (
    <article className={`${styles.card} ${styles.pairingCard}`}>
      <div className={styles.cardHeader}>
        <div>
          <h3>{pairing.name}</h3>
          <p>{pairing.platform}</p>
        </div>
        <span className={`${styles.state} ${styles.statePending}`}>
          <span className={styles.dot} aria-hidden="true" />
          {pairing.state}
        </span>
      </div>

      <p className={styles.displayCode}>
        <code>{pairing.displayCode}</code>
      </p>
      <dl className={styles.detailList}>
        <Detail label="Agent version">{pairing.agentVersion}</Detail>
        <Detail label="Protocol">{pairing.negotiatedProtocol}</Detail>
        <Detail label="Expires">{formatDate(pairing.expiresAt)}</Detail>
      </dl>
      <Capabilities capabilities={pairing.capabilities} />

      <div className={styles.cardActions}>
        <button
          className={styles.primaryButton}
          disabled={busy}
          type="button"
          onClick={() => onAction({ type: 'approve', id: pairing.pairingId })}
        >
          {approvePending ? 'Approving…' : 'Approve'}
        </button>
        <button
          className={styles.dangerButton}
          disabled={busy}
          type="button"
          onClick={() => onAction({ type: 'reject', id: pairing.pairingId })}
        >
          {rejectPending ? 'Rejecting…' : 'Reject'}
        </button>
      </div>
    </article>
  );
}

function DeviceCard({
  device,
  action,
  onAction,
  csrfToken,
  onSessionExpired,
  observedAt,
}: {
  observedAt: number;
  csrfToken: string | null;
  onSessionExpired?: () => void;
  device: DeviceSummary;
  action: DeviceAction | undefined;
  onAction: (nextAction: DeviceAction) => void;
}) {
  const reportedState = device.state.toLowerCase();
  const revoked = device.revokedAt !== null || reportedState === 'revoked';
  const heartbeatRecent =
    device.lastSeenAt !== null && observedAt - new Date(device.lastSeenAt).getTime() < 90_000;
  const healthLabel =
    reportedState === 'degraded' ? 'Degraded' : reportedState === 'error' ? 'Error' : null;
  const reachable = heartbeatRecent && (reportedState === 'online' || healthLabel !== null);
  const displayState = revoked
    ? 'Revoked'
    : reachable
      ? healthLabel
        ? `Online · ${healthLabel}`
        : 'Online'
      : 'Offline';
  const stateClass = revoked
    ? styles.stateRevoked
    : reachable && healthLabel
      ? reportedState === 'error'
        ? styles.stateError
        : styles.stateDegraded
      : '';
  const revokePending = action?.type === 'revoke' && action.id === device.deviceId;

  return (
    <article className={styles.card}>
      <div className={styles.cardHeader}>
        <div>
          <h3>{device.name}</h3>
          <p>{device.platform}</p>
        </div>
        <span className={`${styles.state} ${stateClass}`}>
          <span className={styles.dot} aria-hidden="true" />
          {displayState}
        </span>
      </div>

      <dl className={styles.detailList}>
        <Detail label="Agent version">{device.agentVersion}</Detail>
        <Detail label="Protocol">{device.negotiatedProtocol}</Detail>
        <Detail label="Created">{formatDate(device.createdAt)}</Detail>
        <Detail label="Last seen">{formatDate(device.lastSeenAt)}</Detail>
        {revoked && <Detail label="Revoked">{formatDate(device.revokedAt)}</Detail>}
      </dl>
      <DeviceDeployments
        deviceId={device.deviceId}
        csrfToken={csrfToken}
        revoked={revoked}
        onSessionExpired={onSessionExpired}
      />

      {!revoked && (
        <div className={styles.cardActions}>
          <button
            className={styles.dangerButton}
            disabled={revokePending}
            type="button"
            onClick={() => onAction({ type: 'revoke', id: device.deviceId })}
          >
            {revokePending ? 'Revoking…' : 'Revoke credential'}
          </button>
        </div>
      )}
    </article>
  );
}

function PairingsSection({
  pairings,
  action,
  onAction,
}: {
  pairings: PendingPairingSummary[];
  action: DeviceAction | undefined;
  onAction: (nextAction: DeviceAction) => void;
}) {
  return (
    <section className={styles.section} aria-labelledby="pending-pairings-heading">
      <div className={styles.sectionHeading}>
        <h2 id="pending-pairings-heading">Pending pairings</h2>
        <span className={styles.count}>{pairings.length} pending</span>
      </div>
      {pairings.length > 0 ? (
        <div className={styles.cards}>
          {pairings.map((pairing) => (
            <PairingCard
              action={action}
              key={pairing.pairingId}
              pairing={pairing}
              onAction={onAction}
            />
          ))}
        </div>
      ) : (
        <div className={styles.emptyPanel}>
          <h3>No pending pairings</h3>
          <p>New pairing requests will show up here.</p>
        </div>
      )}
    </section>
  );
}

function DevicesSection({
  observedAt,
  csrfToken,
  onSessionExpired,
  devices,
  action,
  onAction,
}: {
  csrfToken: string | null;
  onSessionExpired?: () => void;
  observedAt: number;
  devices: DeviceSummary[];
  action: DeviceAction | undefined;
  onAction: (nextAction: DeviceAction) => void;
}) {
  return (
    <section className={styles.section} aria-labelledby="enrolled-devices-heading">
      <div className={styles.sectionHeading}>
        <h2 id="enrolled-devices-heading">Enrolled devices</h2>
        <span className={styles.count}>{devices.length} enrolled</span>
      </div>
      {devices.length > 0 ? (
        <div className={styles.cards}>
          {devices.map((device) => (
            <DeviceCard
              observedAt={observedAt}
              csrfToken={csrfToken}
              onSessionExpired={onSessionExpired}
              action={action}
              device={device}
              key={device.deviceId}
              onAction={onAction}
            />
          ))}
        </div>
      ) : (
        <div className={styles.emptyPanel}>
          <h3>No enrolled devices</h3>
          <p>Approved computers will appear here.</p>
        </div>
      )}
    </section>
  );
}

export function DevicesPage({ csrfToken, onSessionExpired }: DevicesPageProps) {
  const queryClient = useQueryClient();
  const devicesQuery = useQuery({
    queryKey: devicesQueryKey,
    queryFn: ({ signal }) => fetchDevices(signal),
    refetchOnWindowFocus: false,
    refetchInterval: 30_000,
    retry: false,
  });
  const actionMutation = useMutation({
    mutationFn: (action: DeviceAction) => {
      if (csrfToken === null) {
        throw new Error(
          'Your session did not include a CSRF token. Refresh the page and sign in again.',
        );
      }

      if (action.type === 'approve') {
        return approvePairing(action.id, csrfToken);
      }

      if (action.type === 'reject') {
        return rejectPairing(action.id, csrfToken);
      }

      return revokeDevice(action.id, csrfToken);
    },
    onError: (error) => {
      if (isUnauthorized(error)) {
        onSessionExpired?.();
      }
    },
    onSuccess: () => {
      void queryClient.invalidateQueries({ queryKey: devicesQueryKey });
    },
  });

  useEffect(() => {
    if (isUnauthorized(devicesQuery.error)) {
      onSessionExpired?.();
    }
  }, [devicesQuery.error, onSessionExpired]);

  if (devicesQuery.isPending) {
    return (
      <div className={styles.page}>
        <header className={styles.pageHeader}>
          <h1>Devices</h1>
          <p>Computers and where skills run.</p>
        </header>
        <LoadingState />
      </div>
    );
  }

  if (devicesQuery.isError) {
    return (
      <div className={styles.page}>
        <header className={styles.pageHeader}>
          <h1>Devices</h1>
          <p>Computers and where skills run.</p>
        </header>
        <ErrorState error={devicesQuery.error} onRetry={() => void devicesQuery.refetch()} />
      </div>
    );
  }

  const devices: DeviceListResponse = devicesQuery.data;
  const action = actionMutation.isPending ? actionMutation.variables : undefined;

  return (
    <div className={styles.page}>
      <header className={styles.pageHeader}>
        <div>
          <h1>Devices</h1>
          <p>Computers and where skills run.</p>
        </div>
      </header>

      {actionMutation.isError && (
        <p className={styles.actionError} role="alert">
          {describeApiError(actionMutation.error)}
        </p>
      )}

      <InstallInstructions />
      <ClientUpdates
        devices={devices.devices}
        csrfToken={csrfToken}
        onSessionExpired={onSessionExpired}
      />

      <PairingsSection
        action={action}
        pairings={devices.pairings}
        onAction={(nextAction) => {
          actionMutation.reset();
          actionMutation.mutate(nextAction);
        }}
      />
      <DevicesSection
        observedAt={devicesQuery.dataUpdatedAt}
        csrfToken={csrfToken}
        onSessionExpired={onSessionExpired}
        action={action}
        devices={devices.devices}
        onAction={(nextAction) => {
          actionMutation.reset();
          actionMutation.mutate(nextAction);
        }}
      />
    </div>
  );
}
