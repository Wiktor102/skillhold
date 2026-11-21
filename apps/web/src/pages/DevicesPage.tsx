import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useEffect, type ReactNode } from "react";
import {
	approvePairing,
	rejectPairing,
	revokeDevice,
	type DeviceListResponse,
	type DeviceSummary,
	type PendingPairingSummary
} from "../api/devices";
import { ApiRequestError, describeApiError, isNetworkError } from "../api/request";
import { useServerConnection } from "../hooks/useServerConnection";
import { devicesQuery as devicesQueryOptions } from "../api/queries";
import styles from "./DevicesPage.module.css";
import { DeviceDeployments } from "../components/DeviceDeployments";
import { DeviceStatus } from "../components/DeviceStatus";
import { ClientUpdates } from "../components/ClientUpdates";
import { InstallInstructions } from "../components/InstallInstructions";

const devicesQueryKey = ["devices"] as const;
const credentialWarningMs = 7 * 24 * 60 * 60 * 1000;

type DevicesPageProps = {
	csrfToken: string | null;
	onSessionExpired?: () => void;
};

type DeviceAction = { type: "approve"; id: string } | { type: "reject"; id: string } | { type: "revoke"; id: string };

const dateFormatter = new Intl.DateTimeFormat(undefined, {
	dateStyle: "medium",
	timeStyle: "short"
});

function formatDate(value: string | null): string {
	if (value === null) {
		return "Never";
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
			{capabilities.map(capability => (
				<li key={capability}>{capability}</li>
			))}
		</ul>
	);
}

function PairingCard({
	pairing,
	recoveryDevice,
	action,
	onAction
}: {
	pairing: PendingPairingSummary;
	recoveryDevice?: DeviceSummary;
	action: DeviceAction | undefined;
	onAction: (nextAction: DeviceAction) => void;
}) {
	const approvePending = action?.type === "approve" && action.id === pairing.pairingId;
	const { isUnavailable } = useServerConnection();
	const rejectPending = action?.type === "reject" && action.id === pairing.pairingId;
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

			{pairing.recoverDeviceId && (
				<p>
					Credential recovery for {recoveryDevice?.name ?? pairing.recoverDeviceId}. Verify the code on that
					computer before approving.
				</p>
			)}
			<p className={styles.displayCode}>
				<code>{pairing.displayCode}</code>
			</p>
			<dl className={styles.detailList}>
				<Detail label="Agent version">{pairing.agentVersion}</Detail>
				<Detail label="Expires">{formatDate(pairing.expiresAt)}</Detail>
				<Detail label="Protocol">{pairing.negotiatedProtocol}</Detail>
			</dl>
			<Capabilities capabilities={pairing.capabilities} />

			<div className={styles.cardActions}>
				<button
					className={styles.primaryButton}
					disabled={isUnavailable || busy}
					type="button"
					onClick={() => onAction({ type: "approve", id: pairing.pairingId })}
				>
					{approvePending ? "Approving…" : "Approve"}
				</button>
				<button
					className={styles.dangerButton}
					disabled={isUnavailable || busy}
					type="button"
					onClick={() => onAction({ type: "reject", id: pairing.pairingId })}
				>
					{rejectPending ? "Rejecting…" : "Reject"}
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
	observedAt
}: {
	observedAt: number;
	csrfToken: string | null;
	onSessionExpired?: () => void;
	device: DeviceSummary;
	action: DeviceAction | undefined;
	onAction: (nextAction: DeviceAction) => void;
}) {
	const reportedState = device.state.toLowerCase();
	const { isUnavailable } = useServerConnection();
	const revoked = device.revokedAt !== null || reportedState === "revoked";
	const revokePending = action?.type === "revoke" && action.id === device.deviceId;
	const credentialExpiresAt = revoked ? null : (device.credentialExpiresAt ?? null);
	const credentialRemaining = credentialExpiresAt === null ? Infinity : Date.parse(credentialExpiresAt) - observedAt;

	return (
		<article className={styles.card}>
			<div className={styles.cardHeader}>
				<div>
					<h3>{device.name}</h3>
					<p>{device.platform}</p>
				</div>
				<DeviceStatus device={device} observedAt={observedAt} onSessionExpired={onSessionExpired} />
			</div>

			<dl className={styles.detailList}>
				<Detail label="Agent version">{device.agentVersion}</Detail>
				<Detail label="Enrolled">{formatDate(device.createdAt)}</Detail>
				<Detail label="Last seen">{formatDate(device.lastSeenAt)}</Detail>
				<Detail label="Protocol">{device.negotiatedProtocol}</Detail>
				{credentialExpiresAt && <Detail label="Credential expires">{formatDate(credentialExpiresAt)}</Detail>}
				{revoked && <Detail label="Revoked">{formatDate(device.revokedAt)}</Detail>}
			</dl>
			{credentialRemaining <= 0 ? (
				<p>
					Device credential expired. On this computer, run{" "}
					<code>
						{device.platform.startsWith("win") ? "Skillhold.Agent.exe" : "skillhold-agent"} pair --recover
					</code>{" "}
					with its existing installation paths, then approve the recovery here. Pending edits stay queued.
				</p>
			) : credentialRemaining <= credentialWarningMs ? (
				<p>Device credential expires soon. Keep this computer connected so it can renew.</p>
			) : null}
			<Capabilities capabilities={device.capabilities} />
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
						disabled={isUnavailable || revokePending}
						type="button"
						onClick={() => onAction({ type: "revoke", id: device.deviceId })}
					>
						{revokePending ? "Revoking…" : "Revoke credential"}
					</button>
				</div>
			)}
		</article>
	);
}

function PairingsSection({
	pairings,
	devices,
	action,
	onAction
}: {
	pairings: PendingPairingSummary[];
	devices: DeviceSummary[];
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
					{pairings.map(pairing => (
						<PairingCard
							action={action}
							key={pairing.pairingId}
							pairing={pairing}
							recoveryDevice={devices.find(device => device.deviceId === pairing.recoverDeviceId)}
							onAction={onAction}
						/>
					))}
				</div>
			) : (
				<div className={styles.emptyPanel}>
					<h3>No pending pairings</h3>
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
	onAction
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
					{devices.map(device => (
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
				</div>
			)}
		</section>
	);
}

export function DevicesPage({ csrfToken, onSessionExpired }: DevicesPageProps) {
	const queryClient = useQueryClient();
	const { isUnavailable } = useServerConnection();
	const devicesQuery = useQuery({
		...devicesQueryOptions,
		refetchOnWindowFocus: false,
		refetchInterval: 30_000,
		retry: false
	});
	const actionMutation = useMutation({
		mutationFn: (action: DeviceAction) => {
			if (csrfToken === null) {
				throw new Error("Your session did not include a CSRF token. Refresh the page and sign in again.");
			}

			if (action.type === "approve") {
				return approvePairing(action.id, csrfToken);
			}

			if (action.type === "reject") {
				return rejectPairing(action.id, csrfToken);
			}

			return revokeDevice(action.id, csrfToken);
		},
		onError: error => {
			if (isUnauthorized(error)) {
				onSessionExpired?.();
			}
		},
		onSuccess: () => {
			void queryClient.invalidateQueries({ queryKey: devicesQueryKey });
		}
	});

	useEffect(() => {
		if (isUnauthorized(devicesQuery.error)) {
			onSessionExpired?.();
		}
	}, [devicesQuery.error, onSessionExpired]);

	if (devicesQuery.isPending && !isUnavailable) {
		return (
			<div className={styles.page}>
				<header className={styles.pageHeader}>
					<h1>Devices</h1>
				</header>
				<LoadingState />
			</div>
		);
	}

	if (!devicesQuery.data) {
		return (
			<div className={styles.page}>
				<header className={styles.pageHeader}>
					<h1>Devices</h1>
				</header>
				{devicesQuery.error && !isNetworkError(devicesQuery.error) ? (
					<ErrorState error={devicesQuery.error} onRetry={() => void devicesQuery.refetch()} />
				) : (
					<p>Device details will load when the connection returns.</p>
				)}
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
				</div>
			</header>

			{devicesQuery.isError && !isNetworkError(devicesQuery.error) && (
				<ErrorState error={devicesQuery.error} onRetry={() => void devicesQuery.refetch()} />
			)}
			{actionMutation.isError && (!isNetworkError(actionMutation.error) || !isUnavailable) && (
				<p className={styles.actionError} role="alert">
					{isNetworkError(actionMutation.error)
						? "The connection interrupted this action. Retry to check its result."
						: describeApiError(actionMutation.error)}
				</p>
			)}

			<InstallInstructions />
			<ClientUpdates devices={devices.devices} csrfToken={csrfToken} onSessionExpired={onSessionExpired} />

			<PairingsSection
				action={action}
				pairings={devices.pairings}
				devices={devices.devices}
				onAction={nextAction => {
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
				onAction={nextAction => {
					actionMutation.reset();
					actionMutation.mutate(nextAction);
				}}
			/>
		</div>
	);
}
