import { deploymentNeedsAttention } from "../api/deploymentStatus";
import { useEffect, useRef, useState } from "react";
import { useQueryClient } from "@tanstack/react-query";
import { Link, useLocation } from "react-router-dom";
import { useComputerInventory } from "../hooks/useComputerInventory";
import { deviceOnline, skillDeviceAction } from "../api/deployments";
import { newOperationId } from "../api/operationId";
import { ApiRequestError, describeApiError, isNetworkError } from "../api/request";
import { useServerConnection } from "../hooks/useServerConnection";
import { lastSeenLabel } from "./lastSeenLabel";
import { SkillActions, SkillPopover } from "./SkillActions";
import styles from "./SkillDelivery.module.css";

export function SkillDelivery({
	skillId,
	name,
	revisionId,
	csrfToken,
	sharingStopped = false,
	isDeleted = false,
	choosingComputer = false,
	onSessionExpired
}: {
	skillId: string;
	name: string;
	revisionId: string;
	csrfToken: string | null;
	sharingStopped?: boolean;
	isDeleted?: boolean;
	choosingComputer?: boolean;
	onSessionExpired?: () => void;
}) {
	const { devices, computers } = useComputerInventory();
	const { hash, key } = useLocation();
	const targetDeviceId = computers.find(({ device }) => hash === `#computer-${device.deviceId}`)?.device.deviceId;
	const targetRow = useRef<HTMLLIElement>(null);
	useEffect(() => {
		const row = targetRow.current;
		if (!targetDeviceId || !row) return;
		row.focus({ preventScroll: true });
		row.scrollIntoView?.({ block: "center" });
	}, [key, targetDeviceId]);
	const { isUnavailable } = useServerConnection();
	const client = useQueryClient();
	const [busy, setBusy] = useState(false);
	const [error, setError] = useState<unknown>(null);
	const [pending, setPending] = useState<Parameters<typeof skillDeviceAction> | null>(null);
	const shareableCopies = choosingComputer
		? computers.flatMap(({ device, inventory }) =>
				(inventory.data?.localSkills ?? [])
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
	async function execute(args: Parameters<typeof skillDeviceAction>) {
		if (isUnavailable || !csrfToken) return;
		setBusy(true);
		setError("");
		setPending(args);
		try {
			await skillDeviceAction(...args);
			await client.invalidateQueries({ queryKey: ["deployment"] });
			setPending(null);
		} catch (error) {
			setError(error);
			if (error instanceof ApiRequestError && error.status === 401) onSessionExpired?.();
		} finally {
			setBusy(false);
		}
	}
	return (
		<section className={styles.panel} aria-label={`Computer delivery for ${name}`}>
			<h2>Computers</h2>
			{choosingComputer && (
				<div className={styles.shareCopies}>
					{shareableCopies.length > 0 ? (
						<>
							<p>Choose a computer's copy to open it and start sharing.</p>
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
							{devices.isPending || computers.some(({ inventory }) => inventory.isPending)
								? "Looking for computer copies…"
								: "Open a computer-specific copy from the Library to start sharing it."}{" "}
							<Link to="/">Open Library</Link>
						</p>
					)}
				</div>
			)}
			{isDeleted && <p>The shared skill was deleted. Keep a computer's edits as a local skill or discard them.</p>}
			{sharingStopped && !isDeleted && (
				<p>
					Sharing has stopped. Resolve any copies that still need attention. Using the shared version keeps a
					one-time copy on that computer.
				</p>
			)}
			{devices.isPending && !isUnavailable && <p role="status">Loading computers…</p>}
			{devices.isError && !isNetworkError(devices.error) && (
				<p role="alert">
					{describeApiError(devices.error)} <button onClick={() => void devices.refetch()}>Retry computers</button>
				</p>
			)}
			{!!error && (!isNetworkError(error) || !isUnavailable) && (
				<p role="alert">
					{isNetworkError(error)
						? "The connection interrupted this action. Retry to check its result."
						: describeApiError(error)}{" "}
					{pending && (
						<button disabled={isUnavailable || busy || !csrfToken} onClick={() => void execute(pending)}>
							Retry same action
						</button>
					)}
					<button
						disabled={isUnavailable || busy}
						onClick={() => {
							setPending(null);
							setError("");
							void client.invalidateQueries({ queryKey: ["deployment"] });
						}}
					>
						Reload computer state
					</button>
				</p>
			)}
			{devices.isSuccess && computers.length === 0 && <p>No paired computers.</p>}
			{computers.length > 0 && (
				<div className={`${styles.columns} ${styles.columnHeadings}`} aria-hidden="true">
					<span>Computer</span>
					<span>Connection</span>
					<span>Skill delivery</span>
				</div>
			)}
			<ul className={styles.computers} aria-label="Paired computers">
				{computers.map(({ device, inventory }) => {
					const state = inventory.data;
					const desired = state?.desired.find(item => item.skillId === skillId && item.targetId === "agents");
					const observed = state?.observed.find(item => item.skillId === skillId && item.targetId === "agents");
					const local =
						state?.localSkills.find(
							item => item.sharedSkillId === skillId && item.relationship === "exception"
						) ??
						state?.localSkills.find(item => item.skillId === observed?.localSkillId) ??
						state?.localSkills.find(item => item.sharedSkillId === skillId && item.relationship === "following");
					const separate = local?.relationship === "exception" || desired?.action === "keep-local";
					const attention =
						deploymentNeedsAttention(observed) || local?.status === "conflict" || local?.status === "invalid";
					const connection =
						isUnavailable || inventory.isError || !Number.isFinite(Date.parse(state?.lastReportedAt ?? ""))
							? "Unknown"
							: deviceOnline(state)
								? "Online"
								: "Offline";
					const delivery =
						observed?.status === "not-present"
							? "No existing copy"
							: observed?.status === "offline"
								? "Pending delivery check"
								: (observed?.status ?? (state ? "Pending" : "Unknown"));
					const lastReported =
						observed &&
						observed.status !== "offline" &&
						observed.status !== "pending" &&
						connection !== "Online";
					const folders = state?.localSkills.filter(item => item.sharedSkillId === skillId && item.location);
					const originals = folders?.filter(item => item.relationship === "source");
					const canViewLocal = (separate || attention) && local;
					const canManage =
						state && (!isDeleted || (attention && local && !separate)) && (!sharingStopped || local);
					const deliveryLabel = separate
						? "Using a computer-specific version"
						: lastReported
							? `Last reported: ${delivery}`
							: delivery;
					function act(action: string) {
						if (
							isUnavailable ||
							!csrfToken ||
							busy ||
							pending ||
							((sharingStopped || isDeleted) && action === "use-local-everywhere")
						)
							return;
						if (
							(action === "use-shared" || action === "discard-local") &&
							!window.confirm(
								isDeleted
									? `Discard the version on ${device.name}? Its files will be removed after the current local version is checked. The shared skill stays deleted.`
									: sharingStopped
										? `Keep a copy of the last shared version on ${device.name}? Sharing stays stopped. The current local version is checked before replacement.`
										: `Use the shared version on ${device.name}? A changed computer-specific version must be checked before replacement.`
							)
						)
							return;
						if (
							action === "use-local-everywhere" &&
							!window.confirm(`Use the version from ${device.name} on all computers?`)
						)
							return;
						void execute([
							device.deviceId,
							skillId,
							{
								operationId: newOperationId(),
								expectedOperationId: desired?.operationId ?? null,
								action,
								expectedSharedRevisionId: revisionId,
								expectedLocalRevisionId: local?.revisionId ?? observed?.localRevisionId ?? null,
								localSkillId: local?.skillId ?? observed?.localSkillId ?? null
							},
							csrfToken
						]);
					}
					return (
						<li
							className={styles.row}
							id={`computer-${device.deviceId}`}
							key={device.deviceId}
							ref={targetDeviceId === device.deviceId ? targetRow : undefined}
							tabIndex={-1}
						>
							<div className={styles.columns}>
								<div className={styles.computerName}>
									<strong>{device.name}</strong>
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
												<dt>Shared skills directory</dt>
												<dd>
													<code>
														{state?.targets.find(target => target.targetId === "agents")
															?.deploymentRoot ?? "HOME/.agents/skills"}
													</code>
												</dd>
											</div>
											{folders?.map(item => (
												<div key={item.skillId}>
													<dt>
														{item.relationship === "source"
															? "Original skill folder"
															: "Skill folder on this computer"}
													</dt>
													<dd>
														<code>{item.location}</code>
													</dd>
												</div>
											))}
										</dl>
									</SkillPopover>
								</div>
								<span className={styles.field}>
									<span className={styles.fieldLabel}>Connection</span>
									<span>{connection}</span>
									{connection !== "Online" && device.lastSeenAt && (
										<span className={styles.lastSeen}>{lastSeenLabel(device.lastSeenAt)}</span>
									)}
								</span>
								<div className={styles.field}>
									<span className={styles.fieldLabel}>Skill delivery</span>
									{inventory.isError && !isNetworkError(inventory.error) ? (
										<span role="alert">
											Could not load delivery.{" "}
											<button onClick={() => void inventory.refetch()}>Retry</button>
										</span>
									) : observed?.errorCode ? (
										<div className={styles.deliveryDetails}>
											<SkillPopover
												hover
												label={`${deliveryLabel}. Delivery details for ${device.name}`}
												triggerContent={
													<span className={styles.deliveryStatus}>{deliveryLabel}</span>
												}
											>
												<p>
													Delivery code: <code>{observed.errorCode}</code>
												</p>
											</SkillPopover>
										</div>
									) : (
										<span className={styles.deliveryStatus}>{deliveryLabel}</span>
									)}
									{attention && (
										<span role="status" className={styles.attention}>
											Needs attention
										</span>
									)}
								</div>
								{(canManage || canViewLocal || !!originals?.length) && (
									<div className={styles.rowActions}>
										<SkillActions label={`Skill actions for ${device.name}`} text="Actions">
											{canManage && !separate && (
												<button
													type="button"
													disabled={isUnavailable || busy || !!pending || !csrfToken}
													onClick={() => act("keep-local")}
												>
													<svg aria-hidden="true" focusable="false" viewBox="0 0 24 24">
														<path d="M3 6.5A1.5 1.5 0 0 1 4.5 5h5l2 2H19.5A1.5 1.5 0 0 1 21 8.5v9a1.5 1.5 0 0 1-1.5 1.5h-15A1.5 1.5 0 0 1 3 17.5z" />
													</svg>
													{attention
														? "Keep this computer's version"
														: "Keep a local version on this computer"}
												</button>
											)}
											{canManage && (isDeleted || sharingStopped || separate || attention) && (
												<button
													disabled={isUnavailable || busy || !!pending || !csrfToken}
													data-danger={isDeleted || undefined}
													onClick={() => act(isDeleted ? "discard-local" : "use-shared")}
												>
													{isDeleted ? "Discard this computer's version" : "Use shared version"}
												</button>
											)}
											{canManage &&
												!sharingStopped &&
												!isDeleted &&
												(separate || attention) &&
												local && (
													<button
														disabled={isUnavailable || busy || !!pending || !csrfToken}
														onClick={() => act("use-local-everywhere")}
													>
														Use this computer's version everywhere
													</button>
												)}
											{canViewLocal && (
												<Link to={`/devices/${device.deviceId}/local/${canViewLocal.skillId}`}>
													{separate ? "View computer-specific skill" : "Read computer version"}
												</Link>
											)}
											{originals?.map(item => (
												<Link
													key={item.skillId}
													to={`/devices/${device.deviceId}/local/${item.skillId}`}
												>
													Read or edit the original on this computer
												</Link>
											))}
										</SkillActions>
									</div>
								)}
							</div>
						</li>
					);
				})}
			</ul>
		</section>
	);
}
