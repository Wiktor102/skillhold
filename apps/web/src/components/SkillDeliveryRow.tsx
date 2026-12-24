import type { UseQueryResult } from "@tanstack/react-query";
import type { Ref } from "react";
import { Link } from "react-router-dom";
import type { DeploymentState } from "../api/deployments";
import { describeDelivery, type SharedSkillDelivery } from "../api/deploymentStatus";
import type { DeviceSummary } from "../api/devices";
import { isNetworkError } from "../api/request";
import { useServerConnection } from "../hooks/useServerConnection";
import { StatusDot } from "./ComputerChip";
import { SkillActions, SkillPopover } from "./SkillActions";
import styles from "./SkillDelivery.module.css";

export type DeviceDelivery = SharedSkillDelivery & {
	device: DeviceSummary;
	inventory: UseQueryResult<DeploymentState>;
	online: boolean;
	/** An open conflict with this device's version. The choice is made on the page. */
	conflictId?: string;
};

/** One device in the list: what its copy is doing, where the files are and what you can do about it. */
export function SkillDeliveryRow({
	delivery: { device, inventory, observed, copies, online, attention, separate, conflictId },
	revisionId,
	disabled,
	separating,
	sharingStopped,
	rowRef,
	onAct,
	onChooseVersion
}: {
	delivery: DeviceDelivery;
	revisionId: string;
	disabled: boolean;
	/** The request to keep a separate version is on its way. */
	separating: boolean;
	sharingStopped: boolean;
	rowRef?: Ref<HTMLLIElement>;
	onAct: (action: string) => void;
	onChooseVersion?: (conflictId: string) => void;
}) {
	const { isUnavailable } = useServerConnection();
	const state = inventory.data;
	const actionLabels: Record<string, string> = {
		"keep-local": attention ? "Keep this device's version" : "Keep a separate version here",
		"use-shared": "Use the shared version",
		"discard-local": "Discard this device's version",
		"use-local-everywhere": "Use this device's version everywhere"
	};
	const actions = conflictId
		? []
		: (observed?.allowedActions?.filter(action => Object.hasOwn(actionLabels, action)) ?? []);
	const folders = copies.filter(item => item.location);
	const originals = folders.filter(item => item.relationship === "source");
	const canViewLocal = (separate || attention) && observed?.localSkillId;
	const pending = observed?.status === "pending" || observed?.status === "offline";
	const waiting =
		pending && state?.desired.some(item => item.operationId === observed.operationId && item.action === "keep-local");
	const status =
		isUnavailable || inventory.isError
			? "Status unknown"
			: !state
				? "Checking…"
				: separating
					? "Requesting a separate version…"
					: waiting
						? "Separate version requested"
						: describeDelivery({
								name: device.name,
								observed,
								attention,
								conflictId,
								online,
								revisionId
							});
	function act(action: string) {
		if (disabled) return;
		if (
			(action === "use-shared" || action === "discard-local") &&
			!window.confirm(
				action === "discard-local"
					? `Discard the version on ${device.name}? Its files will be removed after the current local version is checked. The shared skill stays deleted.`
					: sharingStopped
						? `Keep a copy of the last shared version on ${device.name}? Sharing stays stopped. The current local version is checked before replacement.`
						: `Use the shared version on ${device.name}? A changed device-specific version must be checked before replacement.`
			)
		)
			return;
		if (action === "use-local-everywhere" && !window.confirm(`Use the version from ${device.name} on all devices?`))
			return;
		onAct(action);
	}
	return (
		<li
			className={styles.row}
			id={`computer-${device.deviceId}`}
			ref={rowRef}
			tabIndex={-1}
			data-attention={attention || undefined}
		>
			<StatusDot online={online} />
			<strong className={styles.name} title={device.name}>
				{device.name}
				<span className="visually-hidden">{online ? ", online" : ", offline"}</span>
			</strong>
			<span className={styles.status}>
				{inventory.isError && !isNetworkError(inventory.error) ? (
					<span role="alert">
						Couldn't load this device. <button onClick={() => void inventory.refetch()}>Retry</button>
					</span>
				) : conflictId && state ? (
					<button type="button" className={styles.choose} onClick={() => onChooseVersion?.(conflictId)}>
						{status}
					</button>
				) : observed?.errorCode ? (
					<SkillPopover
						hover
						label={`${status}. Details for ${device.name}`}
						triggerContent={<span>{status}</span>}
					>
						{observed.errorCode === "versions_differ" && actions.length ? (
							<p>
								This copy differs from the shared version. Choose which one to keep from this device's ⋯
								menu.
							</p>
						) : (
							<p>
								Delivery code: <code>{observed.errorCode}</code>
							</p>
						)}
					</SkillPopover>
				) : (
					<span role={separating || waiting || attention ? "status" : undefined}>{status}</span>
				)}
			</span>
			<span className={styles.folder}>
				<SkillPopover
					hover
					label={`Skill folders for ${device.name}`}
					triggerContent={
						<svg aria-hidden="true" focusable="false" viewBox="0 0 24 24">
							<path d="M3 6a2 2 0 0 1 2-2h4l2 3h8a2 2 0 0 1 2 2v8a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2Z" />
						</svg>
					}
				>
					<dl className={styles.folders}>
						<div>
							<dt>Shared skills folder</dt>
							<dd>
								<code>
									{state?.targets.find(target => target.targetId === "agents")?.deploymentRoot ??
										"HOME/.agents/skills"}
								</code>
							</dd>
						</div>
						{folders.map(item => (
							<div key={item.skillId}>
								<dt>
									{item.relationship === "source"
										? "Original skill folder"
										: "Skill folder on this device"}
								</dt>
								<dd>
									<code>{item.location}</code>
								</dd>
							</div>
						))}
					</dl>
				</SkillPopover>
			</span>
			<span className={styles.menu}>
				{(actions.length > 0 || canViewLocal || originals.length > 0) && (
					<SkillActions label={`Skill actions for ${device.name}`}>
						{actions.map(action => (
							<button
								key={action}
								type="button"
								disabled={disabled}
								data-danger={action === "discard-local" || undefined}
								onClick={() => act(action)}
							>
								{actionLabels[action]}
							</button>
						))}
						{canViewLocal && (
							<Link to={`/devices/${device.deviceId}/local/${canViewLocal}`}>Open this device's version</Link>
						)}
						{originals.map(item => (
							<Link key={item.skillId} to={`/devices/${device.deviceId}/local/${item.skillId}`}>
								Open the original on this device
							</Link>
						))}
					</SkillActions>
				)}
			</span>
		</li>
	);
}
