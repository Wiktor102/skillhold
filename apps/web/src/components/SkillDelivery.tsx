import { describeDelivery, hasSharedCopy, sharedSkillOn } from "../api/deploymentStatus";
import { isReadyToShare } from "../api/skillLabels";
import { useEffect, useId, useRef, useState, type ReactNode } from "react";
import { useMutation, useQueryClient } from "@tanstack/react-query";
import { Link, useLocation } from "react-router-dom";
import { useComputerInventory } from "../hooks/useComputerInventory";
import { deviceOnline, newSkillAction, skillDeviceAction, type SkillAction } from "../api/deployments";
import { describeActionError, describeApiError, isNetworkError } from "../api/request";
import { useServerConnection } from "../hooks/useServerConnection";
import { ComputerChip } from "./ComputerChip";
import { SkillSummary } from "./SkillHeader";
import { SkillDeliveryRow } from "./SkillDeliveryRow";
import styles from "./SkillDelivery.module.css";

// Past this many chips, the summary counts the rest; "Manage devices" lists them all.
const maxChips = 4;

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
	onChooseVersion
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
		onSuccess: () => client.invalidateQueries({ queryKey: ["deployment"] })
	});
	const { error, variables } = change;
	const errorMessage = describeActionError(error, isUnavailable);
	const disabled = isUnavailable || !csrfToken || change.isPending || change.isError;
	const rows = computers.map(({ device, inventory }) => {
		const state = inventory.data;
		const delivery = sharedSkillOn(state, skillId);
		const online = !isUnavailable && deviceOnline(state);
		const conflictId = conflicts?.get(device.deviceId);
		return {
			...delivery,
			conflictId,
			device,
			inventory,
			online,
			attention: !!conflictId || delivery.attention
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
	const holding = rows.filter(row => hasSharedCopy(row.observed));
	const shownChips = holding.length > maxChips ? holding.slice(0, maxChips - 1) : holding;
	const shareableCopies = choosingComputer
		? rows.flatMap(({ device, inventory }) =>
				(inventory.data?.localSkills ?? [])
					.filter(item => (item.sharedSkillId ?? item.skillId) === skillId && isReadyToShare(item))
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
								title={`${row.device.name}: ${describeDelivery({ name: row.device.name, revisionId, ...row })}`}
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
			{errorMessage && (
				<p role="alert" className={styles.note}>
					{errorMessage}{" "}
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
					rows.map(row => (
						<SkillDeliveryRow
							key={row.device.deviceId}
							delivery={row}
							revisionId={revisionId}
							disabled={disabled}
							separating={
								change.isPending &&
								variables?.deviceId === row.device.deviceId &&
								variables.request.action === "keep-local" &&
								variables.request.operationId !== row.observed?.operationId
							}
							sharingStopped={sharingStopped}
							rowRef={targetDeviceId === row.device.deviceId ? targetRow : undefined}
							onAct={action =>
								change.mutate(newSkillAction(row.device.deviceId, skillId, revisionId, action, row.observed))
							}
							onChooseVersion={onChooseVersion}
						/>
					))}
			</ul>
		</>
	);
}
