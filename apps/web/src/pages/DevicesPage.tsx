import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useEffect, useState, type ReactNode } from "react";
import { createSearchParams, Link } from "react-router-dom";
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
import { DeviceStatus } from "../components/DeviceStatus";
import { ClientUpdates } from "../components/ClientUpdates";
import { DeviceDialog } from "../components/DeviceDialog";
import { CompactList, CompactListRow } from "../components/CompactList";
import { SkillActions } from "../components/SkillActions";
import { StatusDot } from "../components/ComputerChip";
import { InstallInstructions } from "../components/InstallInstructions";

const devicesQueryKey = devicesQueryOptions.queryKey;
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
			<div>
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

function platformName(platform: string) {
	return /^win/i.test(platform) ? "Windows" : /^linux/i.test(platform) ? "Linux" : platform;
}

function pairingTitle(pairing: PendingPairingSummary, devices: DeviceSummary[]) {
	return pairing.recoverDeviceId
		? "Reconnect " + (devices.find(d => d.deviceId === pairing.recoverDeviceId)?.name ?? pairing.name)
		: null;
}

type Panel = { type: "details" | "revoke" | "recover"; device: DeviceSummary };
function DeviceRow({
	device,
	version,
	observedAt,
	disabled,
	onSessionExpired,
	setPanel
}: {
	device: DeviceSummary;
	version: ReactNode;
	observedAt: number;
	disabled: boolean;
	onSessionExpired?: () => void;
	setPanel: (panel: Panel) => void;
}) {
	const revoked = !!device.revokedAt || device.state.toLowerCase() === "revoked";
	const remaining =
		!revoked && device.credentialExpiresAt ? Date.parse(device.credentialExpiresAt) - observedAt : Infinity;
	return (
		<DeviceStatus device={device} observedAt={observedAt} onSessionExpired={onSessionExpired}>
			{(status, online, count) => (
				<CompactListRow
					title={
						<span role="heading" aria-level={2} title={device.name}>
							{device.name}
						</span>
					}
					description={
						<>
							{platformName(device.platform)}
							{count !== undefined && " · " + count + (count === 1 ? " skill" : " skills")}
						</>
					}
					secondary={
						<>
							<span className={styles.dot}>
								<StatusDot online={online && remaining > 0} />
							</span>
							<div className={styles.connection}>
								{remaining <= 0 ? (
									<button className={styles.link} onClick={() => setPanel({ type: "recover", device })}>
										Needs to reconnect
									</button>
								) : (
									<>
										{status}
										{remaining <= credentialWarningMs && <small>Expires soon</small>}
									</>
								)}
							</div>
						</>
					}
					end={<div className={styles.version}>{version}</div>}
					action={
						<SkillActions compact text="⋯" label={"Actions for " + device.name}>
							{!revoked && (
								<Link
									to={{
										pathname: "/",
										search: createSearchParams({
											group: "computer",
											device: device.deviceId
										}).toString()
									}}
								>
									View skills
								</Link>
							)}
							<button onClick={() => setPanel({ type: "details", device })}>Technical details</button>
							{!revoked && (
								<button
									data-danger
									disabled={disabled}
									onClick={() => {
										setPanel({ type: "revoke", device });
									}}
								>
									Revoke
								</button>
							)}
						</SkillActions>
					}
				/>
			)}
		</DeviceStatus>
	);
}

function Confirmation({ title, code, actions }: { title: string; code: string; actions: ReactNode }) {
	return (
		<>
			<strong>{title}</strong>
			<p>Check that it shows the same code.</p>
			<div className={styles.code}>{code}</div>
			<footer>{actions}</footer>
		</>
	);
}

export function DevicesPage({ csrfToken, onSessionExpired }: DevicesPageProps) {
	const [panel, setPanel] = useState<Panel | null>(null);
	const [initial, setInitial] = useState<string[] | null>(null);
	const [connected, setConnected] = useState<string | null>(null);
	const queryClient = useQueryClient();
	const { isUnavailable } = useServerConnection();
	const devicesQuery = useQuery({
		...devicesQueryOptions,
		refetchOnWindowFocus: false,
		refetchInterval: (initial && !connected) || panel?.type === "recover" ? 2000 : 30_000,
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
		onSuccess: (_, action) => {
			if (action.type === "revoke" || panel?.type === "recover") setPanel(null);
			if (action.type !== "revoke") {
				queryClient.setQueryData(
					["devices"],
					(data: DeviceListResponse | undefined) =>
						data && { ...data, pairings: data.pairings.filter(p => p.pairingId !== action.id) }
				);
			}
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
	const busy = actionMutation.isPending;
	const disabled = isUnavailable || busy || !csrfToken;
	const error = actionMutation.isError && (!isNetworkError(actionMutation.error) || !isUnavailable) && (
		<p role="alert" className={styles.actionError}>
			{isNetworkError(actionMutation.error)
				? "The connection interrupted this action. Retry to check its result."
				: describeApiError(actionMutation.error)}
		</p>
	);
	function start() {
		actionMutation.reset();
		setInitial(devices.pairings.map(p => p.pairingId));
		setConnected(null);
	}
	function close() {
		setInitial(null);
		setPanel(null);
		setConnected(null);
		actionMutation.reset();
	}
	const recovery =
		panel?.type === "recover" ? devices.pairings.find(p => p.recoverDeviceId === panel.device.deviceId) : undefined;
	const pairing = initial ? devices.pairings.find(p => !initial.includes(p.pairingId)) : undefined;
	function actions(p: PendingPairingSummary, inside = false) {
		return (
			<>
				<button
					className={styles.secondaryButton}
					disabled={disabled}
					onClick={() => actionMutation.mutate({ type: "reject", id: p.pairingId })}
				>
					Reject
				</button>
				<button
					className={styles.primaryButton}
					disabled={disabled}
					onClick={() =>
						actionMutation.mutate(
							{ type: "approve", id: p.pairingId },
							{
								onSuccess: () => {
									if (inside) setConnected(p.name);
								}
							}
						)
					}
				>
					Codes match
				</button>
			</>
		);
	}
	return (
		<div className={styles.page}>
			<header className={styles.pageHeader}>
				<h1>Devices</h1>
				<button className={styles.primaryButton} onClick={start} disabled={busy}>
					Add device
				</button>
			</header>
			{devicesQuery.isError && !isNetworkError(devicesQuery.error) && (
				<ErrorState error={devicesQuery.error} onRetry={() => void devicesQuery.refetch()} />
			)}
			{!panel && !initial && error}
			{!initial &&
				!recovery &&
				devices.pairings.map(p => (
					<div key={p.pairingId} className={styles.banner}>
						<strong>
							{pairingTitle(p, devices.devices) ?? (
								<>
									“<span>{p.name}</span>” wants to connect
								</>
							)}
						</strong>
						<span>
							Code <code>{p.displayCode}</code>
						</span>
						{actions(p)}
					</div>
				))}
			{!devices.devices.length && !devices.pairings.length && (
				<p className={styles.statePanel}>Add your first device to sync your shared skills.</p>
			)}
			<ClientUpdates
				devices={devices.devices}
				csrfToken={csrfToken}
				onSessionExpired={onSessionExpired}
				onInstall={start}
			>
				{(version, releases) => {
					const key = releases.find(r => r.version === panel?.device.agentVersion)?.trustKeyId;
					return (
						<>
							<CompactList aligned className={styles.list}>
								{devices.devices.map(device => (
									<DeviceRow
										key={device.deviceId}
										device={device}
										version={version(device)}
										observedAt={devicesQuery.dataUpdatedAt}
										disabled={disabled}
										onSessionExpired={onSessionExpired}
										setPanel={next => {
											if (!busy) {
												actionMutation.reset();
												setPanel(next);
											}
										}}
									/>
								))}
							</CompactList>
							{panel && (
								<DeviceDialog
									busy={busy}
									title={
										(panel.type === "revoke"
											? "Revoke access for "
											: panel.type === "recover"
												? "Reconnect "
												: "Technical details · ") + panel.device.name
									}
									onClose={close}
								>
									{panel.type === "details" ? (
										<dl className={styles.detailList}>
											<Detail label="Agent version">{panel.device.agentVersion}</Detail>
											<Detail label="Protocol">{panel.device.negotiatedProtocol}</Detail>
											<Detail label="Capabilities">
												{panel.device.capabilities.join(", ") || "None"}
											</Detail>
											<Detail label="Enrolled">{formatDate(panel.device.createdAt)}</Detail>
											<Detail label="Last seen">{formatDate(panel.device.lastSeenAt)}</Detail>
											{panel.device.credentialExpiresAt && (
												<Detail label="Credential expires">
													{formatDate(panel.device.credentialExpiresAt)}
												</Detail>
											)}
											{panel.device.revokedAt && (
												<Detail label="Revoked">{formatDate(panel.device.revokedAt)}</Detail>
											)}
											{key && (
												<Detail label="Catalog signing key for this version">
													<code>{key}</code>
												</Detail>
											)}
										</dl>
									) : panel.type === "recover" ? (
										recovery ? (
											<>
												<Confirmation
													key={recovery.pairingId}
													title="This device wants to reconnect."
													code={recovery.displayCode}
													actions={actions(recovery)}
												/>
												{error}
											</>
										) : (
											<p>
												Device credential expired. On this device, run{" "}
												<code>
													{/^win/i.test(panel.device.platform)
														? "Skillhold.Agent.exe"
														: "skillhold-agent"}{" "}
													pair --recover
												</code>{" "}
												with its existing installation paths, then confirm the matching code here.
												Pending edits stay queued.
											</p>
										)
									) : (
										<>
											<p>
												This device will stop syncing and must reconnect before it can access your
												skills again.
											</p>
											{error}
											<footer>
												<button className={styles.secondaryButton} disabled={busy} onClick={close}>
													Cancel
												</button>
												<button
													className={styles.dangerButton}
													disabled={disabled}
													onClick={() =>
														actionMutation.mutate({ type: "revoke", id: panel.device.deviceId })
													}
												>
													Revoke access
												</button>
											</footer>
										</>
									)}
								</DeviceDialog>
							)}
						</>
					);
				}}
			</ClientUpdates>
			{initial && (
				<InstallInstructions
					onClose={close}
					busy={busy}
					onAnother={start}
					connected={connected}
					error={error}
					pending={devices.pairings
						.filter(p => initial.includes(p.pairingId))
						.map(p => (
							<button
								key={p.pairingId}
								className={styles.link}
								onClick={() => setInitial(initial.filter(id => id !== p.pairingId))}
							>
								{pairingTitle(p, devices.devices) ?? "Review request from " + p.name}
							</button>
						))}
					confirmation={
						pairing && (
							<Confirmation
								key={pairing.pairingId}
								title={
									pairingTitle(pairing, devices.devices) ??
									"“" + pairing.name + "” (" + platformName(pairing.platform) + ") wants to connect"
								}
								code={pairing.displayCode}
								actions={actions(pairing, true)}
							/>
						)
					}
				/>
			)}
		</div>
	);
}
