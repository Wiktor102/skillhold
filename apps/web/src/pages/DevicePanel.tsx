import type { ReactNode } from "react";
import type { DeviceSummary } from "../api/devices";
import { Dialog } from "../components/Dialog";
import styles from "./DevicesPage.module.css";

export type Panel = { type: "details" | "revoke" | "recover"; device: DeviceSummary };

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

function Detail({ label, children }: { label: string; children: ReactNode }) {
	return (
		<div className={styles.detail}>
			<dt>{label}</dt>
			<dd>{children}</dd>
		</div>
	);
}

const titles = { details: "Technical details · ", revoke: "Revoke access for ", recover: "Reconnect " };

/** The dialog a device row opens: its details, or revoking or reconnecting it. */
export function DevicePanel({
	type,
	device,
	signingKey,
	confirmation,
	error,
	busy,
	disabled,
	onRevoke,
	onClose
}: Panel & {
	signingKey: string | undefined;
	/** The code to check, once the device asks to reconnect. */
	confirmation: ReactNode;
	error: ReactNode;
	busy: boolean;
	disabled: boolean;
	onRevoke: () => void;
	onClose: () => void;
}) {
	return (
		<Dialog busy={busy} title={titles[type] + device.name} onClose={onClose}>
			{type === "details" && (
				<dl className={styles.detailList}>
					<Detail label="Agent version">{device.agentVersion}</Detail>
					<Detail label="Protocol">{device.negotiatedProtocol}</Detail>
					<Detail label="Capabilities">{device.capabilities.join(", ") || "None"}</Detail>
					<Detail label="Enrolled">{formatDate(device.createdAt)}</Detail>
					<Detail label="Last seen">{formatDate(device.lastSeenAt)}</Detail>
					{device.credentialExpiresAt && (
						<Detail label="Credential expires">{formatDate(device.credentialExpiresAt)}</Detail>
					)}
					{device.revokedAt && <Detail label="Revoked">{formatDate(device.revokedAt)}</Detail>}
					{signingKey && (
						<Detail label="Catalog signing key for this version">
							<code>{signingKey}</code>
						</Detail>
					)}
				</dl>
			)}
			{type === "recover" &&
				(confirmation ? (
					<>
						{confirmation}
						{error}
					</>
				) : (
					<p>
						Device credential expired. On this device, run{" "}
						<code>
							{/^win/i.test(device.platform) ? "Skillhold.Agent.exe" : "skillhold-agent"} pair --recover
						</code>{" "}
						with its existing installation paths, then confirm the matching code here. Pending edits stay queued.
					</p>
				))}
			{type === "revoke" && (
				<>
					<p>This device will stop syncing and must reconnect before it can access your skills again.</p>
					{error}
					<footer>
						<button className={styles.secondaryButton} disabled={busy} onClick={onClose}>
							Cancel
						</button>
						<button className={styles.dangerButton} disabled={disabled} onClick={onRevoke}>
							Revoke access
						</button>
					</footer>
				</>
			)}
		</Dialog>
	);
}
