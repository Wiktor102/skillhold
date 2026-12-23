import { deliveryLabel } from "../api/deploymentStatus";
import { useEffect, useId, useRef, useState, type ReactNode } from "react";
import { useMutation, useQueryClient } from "@tanstack/react-query";
import { Link, useLocation } from "react-router-dom";
import { useComputerInventory } from "../hooks/useComputerInventory";
import {
	deviceOnline,
	newSkillAction,
	skillDeviceAction,
	type DeploymentState,
	type LocalInventory,
	type SkillAction
} from "../api/deployments";
import { ApiRequestError, describeApiError, isNetworkError } from "../api/request";
import { useServerConnection } from "../hooks/useServerConnection";
import { ComputerChip, StatusDot } from "./ComputerChip";
import { SkillSummary } from "./SkillHeader";
import { SkillActions, SkillPopover } from "./SkillActions";
import styles from "./SkillDelivery.module.css";

type Observation = DeploymentState["observed"][number];

// Deliveries that leave no copy of the shared skill on the device.
const absent = new Set(["disabled", "retained", "not-present"]);
// Past this many chips, the summary counts the rest; "Manage devices" lists them all.
const maxChips = 4;

function needsAttention(observed: Observation | undefined, copies: LocalInventory[]) {
	return observed?.needsAttention === true || copies.some(item => item.status === "conflict" || item.status === "invalid");
}

/** What a device's copy of the skill is doing, in words a person reads at a glance. */
function describeComputer({
	name,
	observed,
	attention,
	conflictId,
	online,
	revisionId
}: {
	name: string;
	conflictId?: string;
	observed: Observation | undefined;
	attention: boolean;
	online: boolean;
	revisionId: string;
}) {
	if (conflictId) return "Changed on this device · choose a version";
	if (attention)
		return observed?.status === "conflict"
			? "Changed on this device · choose a version"
			: observed?.status === "failed"
				? "Couldn't update · needs attention"
				: "Needs attention";
	if (!observed) return online ? `Waiting for ${name}` : "Offline · will update when it reconnects";
	switch (observed.status) {
		case "applied":
		case "coupled":
			return "Up to date";
		case "pending":
			return `Waiting for ${name}`;
		case "offline":
			return observed.appliedRevisionId === revisionId
				? "Offline · up to date"
				: "Offline · will update when it reconnects";
		case "local":
			return "Uses its own version";
		case "disabled":
			return "Turned off on this device";
		case "retained":
			return "Keeps a copy that no longer syncs";
		case "not-present":
			return "Not on this device";
		case "conflict":
			return "Changed on this device";
		case "failed":
			return "Couldn't update";
		default:
			return deliveryLabel(observed.status);
	}
}

/**
 * Where a shared skill lives: a summary line of devices, and a list that opens from "Manage devices" with each
 * device's status and actions. The list opens by itself when a device needs attention.
 */
export function SkillDelivery({
	skillId,
	name,
	revisionId,
	csrfToken,
	sharingStopped = false,
	isDeleted = false,
	choosingComputer = false,
	action,
	conflicts,
	checkingConflicts = false,
	onChooseVersion,
	onSessionExpired
}: {
	skillId: string;
	name: string;
	revisionId: string;
	csrfToken: string | null;
	sharingStopped?: boolean;
	isDeleted?: boolean;
	choosingComputer?: boolean;
	/** An inline action at the end of the summary line, such as Start sharing. */
	action?: ReactNode;
	/** Open conflicts by the device they came from. Their choices are on the page, not in the device's menu. */
	conflicts?: ReadonlyMap<string, string>;
	/** Conflicts are still loading, so a device that needs attention may turn out to have one. */
	checkingConflicts?: boolean;
	onChooseVersion?: (conflictId: string) => void;
	onSessionExpired?: () => void;
}) {
	const { devices, computers } = useComputerInventory();
	const { hash, key } = useLocation();
	const targetDeviceId = computers.find(({ device }) => hash === `#computer-${device.deviceId}`)?.device.deviceId;
	const targetRow = useRef<HTMLLIElement>(null);
	const listId = useId();
	const [expanded, setExpanded] = useState<{ open: boolean; reason: string } | null>(null);
	const { isUnavailable } = useServerConnection();
	const client = useQueryClient();
	const change = useMutation({
		mutationFn: (action: SkillAction) => {
			if (!csrfToken) throw new Error("Sign in again before changing device skills.");
			return skillDeviceAction(action, csrfToken);
		},
		// Keep the list open while someone acts on a device, even once the attention that opened it clears.
		onMutate: () => setExpanded({ open: true, reason: openReason }),
		onSuccess: () => client.invalidateQueries({ queryKey: ["deployment"] }),
		onError: error => {
			if (error instanceof ApiRequestError && error.status === 401) onSessionExpired?.();
		}
	});
	const { error, variables } = change;
	const disabled = isUnavailable || !csrfToken || change.isPending || change.isError;
	const rows = computers.map(({ device, inventory }) => {
		const state = inventory.data;
		const observed = state?.observed.find(item => item.skillId === skillId && item.targetId === "agents");
		const copies = state?.localSkills.filter(item => item.sharedSkillId === skillId) ?? [];
		const online = !isUnavailable && deviceOnline(state);
		const conflictId = conflicts?.get(device.deviceId);
		return {
			conflictId,
			device,
			inventory,
			state,
			observed,
			copies,
			online,
			attention: !!conflictId || needsAttention(observed, copies),
			separate: observed?.status === "local" || copies.some(item => item.relationship === "exception")
		};
	});
	// A conflict has its own panel on the page, so it doesn't need the list open as well.
	const anyAttention = !checkingConflicts && rows.some(row => row.attention && !row.conflictId);
	// Problems never hide behind the toggle: attention, a failed action or a link to one device opens the list,
	// and each new one reopens it after someone closed it.
	const autoOpen = anyAttention || !!targetDeviceId || !!error;
	const openReason: string = `${anyAttention}|${targetDeviceId ? key : ""}|${error ? change.submittedAt : ""}`;
	const open = expanded && (expanded.reason === openReason || !autoOpen) ? expanded.open : autoOpen;
	useEffect(() => {
		const row = targetRow.current;
		if (!targetDeviceId || !row) return;
		row.focus({ preventScroll: true });
		row.scrollIntoView?.({ block: "center" });
	}, [key, targetDeviceId]);
	const conflictExplains = !anyAttention && rows.some(row => row.conflictId);
	const holding = rows.filter(row => row.observed && !absent.has(row.observed.status));
	const shownChips = holding.length > maxChips ? holding.slice(0, maxChips - 1) : holding;
	const shareableCopies = choosingComputer
		? rows.flatMap(({ device, state }) =>
				(state?.localSkills ?? [])
					.filter(
						item =>
							(item.sharedSkillId ?? item.skillId) === skillId &&
							(item.kind === "personal" || item.kind === "managed") &&
							item.relationship !== "following" &&
							item.relationship !== "alias" &&
							item.status === "available" &&
							item.revisionId
					)
					.map(item => ({ device, item }))
			)
		: [];
	const inventoriesPending = devices.isPending || rows.some(({ inventory }) => inventory.isPending);
	return (
		<>
			<SkillSummary>
				<span>{isDeleted ? "Deleted" : sharingStopped ? "Not shared" : "Shared"}</span>
				{devices.isPending && !isUnavailable ? (
					<span role="status">Loading devices…</span>
				) : devices.isSuccess && rows.length === 0 ? (
					<span>No paired devices</span>
				) : holding.length === 0 ? (
					<span>{inventoriesPending ? "Checking devices…" : "Not on any device yet"}</span>
				) : (
					<span data-group="">
						{shownChips.map(row => (
							<ComputerChip
								key={row.device.deviceId}
								name={row.device.name}
								kind={row.separate ? "local" : "shared"}
								online={row.online}
								attention={row.attention && !row.conflictId}
								title={`${row.device.name}: ${describeComputer({ name: row.device.name, revisionId, ...row })}`}
							/>
						))}
						{holding.length > shownChips.length && (
							<ComputerChip
								kind="more"
								name={`+${holding.length - shownChips.length}`}
								title={`${holding.length - shownChips.length} more devices`}
							/>
						)}
					</span>
				)}
				{action}
				{rows.length > 0 && (
					<button
						type="button"
						data-link=""
						aria-expanded={open}
						aria-controls={listId}
						onClick={() => setExpanded({ open: !open, reason: openReason })}
					>
						Manage devices
						<svg aria-hidden="true" focusable="false" viewBox="0 0 24 24">
							<path d="m6 9 6 6 6-6" />
						</svg>
					</button>
				)}
			</SkillSummary>
			{choosingComputer && (
				<div className={styles.note}>
					{shareableCopies.length > 0 ? (
						<>
							<p>Choose a device's copy to open it and start sharing.</p>
							<ul>
								{shareableCopies.map(({ device, item }) => (
									<li key={`${device.deviceId}:${item.skillId}`}>
										<Link to={`/devices/${device.deviceId}/local/${item.skillId}`}>
											{item.name} on {device.name}
										</Link>
									</li>
								))}
							</ul>
						</>
					) : (
						<p>
							{inventoriesPending
								? "Looking for device copies…"
								: "Open a device-specific copy from the Library to start sharing it."}{" "}
							<Link to="/">Open Library</Link>
						</p>
					)}
				</div>
			)}
			{isDeleted && !conflictExplains && (
				<p className={styles.note}>
					The shared skill was deleted. Keep a device's edits as a local skill or discard them.
				</p>
			)}
			{sharingStopped && !isDeleted && !conflictExplains && (
				<p className={styles.note}>
					Sharing has stopped. Resolve any copies that still need attention. Using the shared version keeps a
					one-time copy on that device.
				</p>
			)}
			{devices.isError && !isNetworkError(devices.error) && (
				<p role="alert" className={styles.note}>
					{describeApiError(devices.error)} <button onClick={() => void devices.refetch()}>Retry devices</button>
				</p>
			)}
			{!!error && (!isNetworkError(error) || !isUnavailable) && (
				<p role="alert" className={styles.note}>
					{isNetworkError(error)
						? "The connection interrupted this action. Retry to check its result."
						: describeApiError(error)}{" "}
					{variables && (
						<button disabled={isUnavailable || !csrfToken} onClick={() => change.mutate(variables)}>
							Retry same action
						</button>
					)}
					<button
						disabled={isUnavailable}
						onClick={() => {
							change.reset();
							void client.invalidateQueries({ queryKey: ["deployment"] });
						}}
					>
						Reload device state
					</button>
				</p>
			)}
			<ul className={styles.computers} id={listId} hidden={!open} aria-label={`Devices with ${name}`}>
				{open &&
					rows.map(({ device, inventory, state, observed, copies, online, attention, separate, conflictId }) => {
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
						const requesting =
							change.isPending &&
							variables?.deviceId === device.deviceId &&
							variables.skillId === skillId &&
							variables.request.action === "keep-local" &&
							variables.request.operationId !== observed?.operationId;
						const waiting =
							pending &&
							state?.desired.some(
								item => item.operationId === observed.operationId && item.action === "keep-local"
							);
						const status =
							isUnavailable || inventory.isError
								? "Status unknown"
								: !state
									? "Checking…"
									: requesting
										? "Requesting a separate version…"
										: waiting
											? "Separate version requested"
											: describeComputer({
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
							if (
								action === "use-local-everywhere" &&
								!window.confirm(`Use the version from ${device.name} on all devices?`)
							)
								return;
							change.mutate(newSkillAction(device.deviceId, skillId, revisionId, action, observed));
						}
						return (
							<li
								className={styles.row}
								id={`computer-${device.deviceId}`}
								key={device.deviceId}
								ref={targetDeviceId === device.deviceId ? targetRow : undefined}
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
											Couldn't load this device.{" "}
											<button onClick={() => void inventory.refetch()}>Retry</button>
										</span>
									) : conflictId && state ? (
										<button
											type="button"
											className={styles.choose}
											onClick={() => onChooseVersion?.(conflictId)}
										>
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
													This copy differs from the shared version. Choose which one to keep from
													this device's ⋯ menu.
												</p>
											) : (
												<p>
													Delivery code: <code>{observed.errorCode}</code>
												</p>
											)}
										</SkillPopover>
									) : (
										<span role={requesting || waiting || attention ? "status" : undefined}>
											{status}
										</span>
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
														{state?.targets.find(target => target.targetId === "agents")
															?.deploymentRoot ?? "HOME/.agents/skills"}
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
												<Link to={`/devices/${device.deviceId}/local/${canViewLocal}`}>
													Open this device's version
												</Link>
											)}
											{originals.map(item => (
												<Link
													key={item.skillId}
													to={`/devices/${device.deviceId}/local/${item.skillId}`}
												>
													Open the original on this device
												</Link>
											))}
										</SkillActions>
									)}
								</span>
							</li>
						);
					})}
			</ul>
		</>
	);
}
