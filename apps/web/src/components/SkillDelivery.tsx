import { deploymentNeedsAttention } from "../api/deploymentStatus";
import { useState } from "react";
import { useQueryClient } from "@tanstack/react-query";
import { Link } from "react-router-dom";
import { useComputerInventory } from "../hooks/useComputerInventory";
import { deviceOnline, skillDeviceAction } from "../api/deployments";
import { newOperationId } from "../api/operationId";
import { ApiRequestError, describeApiError, isNetworkError } from "../api/request";
import { useServerConnection } from "../hooks/useServerConnection";
import { lastSeenLabel } from "./lastSeenLabel";
import styles from "./DeviceDeployments.module.css";

export function SkillDelivery({
	skillId,
	name,
	revisionId,
	csrfToken,
	sharingStopped = false,
	isDeleted = false,
	onSessionExpired
}: {
	skillId: string;
	name: string;
	revisionId: string;
	csrfToken: string | null;
	sharingStopped?: boolean;
	isDeleted?: boolean;
	onSessionExpired?: () => void;
}) {
	const { devices, computers } = useComputerInventory();
	const { isUnavailable } = useServerConnection();
	const client = useQueryClient();
	const [busy, setBusy] = useState(false);
	const [error, setError] = useState<unknown>(null);
	const [pending, setPending] = useState<Parameters<typeof skillDeviceAction> | null>(null);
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
			{computers.map(({ device, inventory }) => {
				const state = inventory.data;
				const desired = state?.desired.find(item => item.skillId === skillId && item.targetId === "agents");
				const observed = state?.observed.find(item => item.skillId === skillId && item.targetId === "agents");
				const local =
					state?.localSkills.find(item => item.sharedSkillId === skillId && item.relationship === "exception") ??
					state?.localSkills.find(item => item.skillId === observed?.localSkillId) ??
					state?.localSkills.find(item => item.sharedSkillId === skillId && item.relationship === "following");
				const separate = local?.relationship === "exception" || desired?.action === "keep-local";
				const attention =
					deploymentNeedsAttention(observed) || local?.status === "conflict" || local?.status === "invalid";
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
					<div className={styles.row} key={device.deviceId}>
						<strong>{device.name}</strong>
						{separate && (
							<span>
								{isUnavailable
									? lastSeenLabel(device.lastSeenAt)
									: deviceOnline(state)
										? "Online"
										: "Offline"}
							</span>
						)}
						{inventory.isError && !isNetworkError(inventory.error) ? (
							<span role="alert">
								Could not load delivery. <button onClick={() => void inventory.refetch()}>Retry</button>
							</span>
						) : (
							<span>
								{separate
									? "Using a computer-specific version"
									: isUnavailable
										? `Last reported: ${observed?.status ?? "Pending"}`
										: !deviceOnline(state)
											? "Offline · Pending delivery check"
											: observed?.status === "not-present"
												? "No existing copy"
												: (observed?.status ?? "Pending")}
							</span>
						)}
						{separate && local && (
							<Link to={`/devices/${device.deviceId}/local/${local.skillId}`}>
								View computer-specific skill
							</Link>
						)}
						{attention && <span role="status">Needs attention</span>}
						<details>
							<summary>Locations and delivery details</summary>
							<p>
								Shared skills directory:{" "}
								<code>
									{state?.targets.find(target => target.targetId === "agents")?.deploymentRoot ??
										"HOME/.agents/skills"}
								</code>
							</p>
							{state?.localSkills
								.filter(item => item.sharedSkillId === skillId && item.location)
								.map(item => (
									<p key={item.skillId}>
										{item.relationship === "source"
											? "Original skill folder"
											: "Skill folder on this computer"}
										: <code>{item.location}</code>
										{item.relationship === "source" && (
											<>
												{" "}
												<Link to={`/devices/${device.deviceId}/local/${item.skillId}`}>
													Read or edit the original on this computer
												</Link>
											</>
										)}
									</p>
								))}
							{observed?.errorCode && (
								<p>
									Delivery code: <code>{observed.errorCode}</code>
								</p>
							)}
						</details>
						{attention && !separate && local && (
							<Link to={`/devices/${device.deviceId}/local/${local.skillId}`}>Read computer version</Link>
						)}
						{state && (!isDeleted || (attention && local && !separate)) && (!sharingStopped || local) && (
							<details className="skill-actions">
								<summary aria-label={`Skill actions for ${device.name}`}>•••</summary>
								<div className="skill-action-menu">
									{!separate && (
										<button
											disabled={isUnavailable || busy || !!pending || !csrfToken}
											onClick={() => act("keep-local")}
										>
											{attention
												? "Keep this computer's version"
												: "Keep a local version on this computer"}
										</button>
									)}
									{(isDeleted || sharingStopped || separate || attention) && (
										<button
											disabled={isUnavailable || busy || !!pending || !csrfToken}
											onClick={() => act(isDeleted ? "discard-local" : "use-shared")}
										>
											{isDeleted ? "Discard this computer's version" : "Use shared version"}
										</button>
									)}
									{!sharingStopped && !isDeleted && (separate || attention) && local && (
										<button
											disabled={isUnavailable || busy || !!pending || !csrfToken}
											onClick={() => act("use-local-everywhere")}
										>
											Use this computer's version everywhere
										</button>
									)}
								</div>
							</details>
						)}
					</div>
				);
			})}
		</section>
	);
}
