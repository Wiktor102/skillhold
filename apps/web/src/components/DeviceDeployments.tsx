import { builtinLabel, isBuiltin } from "../api/skillLabels";
import { useQuery } from "@tanstack/react-query";
import { useEffect } from "react";
import { Link } from "react-router-dom";
import { deploymentQuery, libraryQuery } from "../api/queries";
import { deviceOnline } from "../api/deployments";
import { describeApiError, ApiRequestError } from "../api/request";
import styles from "./DeviceDeployments.module.css";

export function DeviceDeployments({
	deviceId,
	revoked,
	onSessionExpired
}: {
	deviceId: string;
	csrfToken: string | null;
	revoked: boolean;
	onSessionExpired?: () => void;
}) {
	const inventory = useQuery({ ...deploymentQuery(deviceId), refetchInterval: 30_000 });
	const library = useQuery(libraryQuery(true));
	useEffect(() => {
		if ([inventory.error, library.error].some(error => error instanceof ApiRequestError && error.status === 401))
			onSessionExpired?.();
	}, [inventory.error, library.error, onSessionExpired]);
	if (inventory.isPending || library.isPending) return <p role="status">Loading inventory…</p>;
	if (inventory.isError || library.isError)
		return (
			<p role="alert">
				{describeApiError(inventory.error ?? library.error)}{" "}
				<button
					onClick={() => {
						void inventory.refetch();
						void library.refetch();
					}}
				>
					Retry inventory
				</button>
			</p>
		);
	const state = inventory.data;
	const attention = new Set([
		...state.observed
			.filter(item => item.status === "conflict" || item.status === "failed" || item.errorCode)
			.map(item => item.skillId),
		...state.localSkills
			.filter(item => item.status === "conflict" || item.status === "invalid")
			.map(item => item.sharedSkillId ?? item.skillId)
	]).size;
	return (
		<section className={styles.panel} aria-label="Computer skills">
			<p className={styles.meta}>
				{revoked ? "Revoked" : deviceOnline(state) ? "Online" : "Offline"} ·{" "}
				{state.lastReportedAt
					? `Inventory reported ${new Date(state.lastReportedAt).toLocaleString()}`
					: "No inventory reported"}
			</p>
			<p role="status">
				{revoked
					? "Revoked"
					: attention
						? `${attention} ${attention === 1 ? "skill needs" : "skills need"} attention`
						: !state.lastReportedAt
							? "Waiting for the first inventory"
							: !deviceOnline(state)
								? "Reconnect this computer to check delivery"
								: state.observed.some(item => item.status === "pending")
									? "Syncing skills"
									: "Ready"}
				{attention > 0 && (
					<>
						{" "}
						· <Link to="/">Review skills in Library</Link>
					</>
				)}
			</p>
			<h4 className={styles.inventoryHeading}>Shared skills</h4>
			{library.data.skills
				.filter(
					skill =>
						(!skill.isDeleted && skill.isShared !== false) ||
						state.observed.some(
							item =>
								item.skillId === skill.skillId &&
								(item.status === "conflict" || item.status === "failed" || item.errorCode)
						) ||
						state.localSkills.some(
							item =>
								item.sharedSkillId === skill.skillId &&
								(item.status === "conflict" || item.status === "invalid")
						)
				)
				.map(skill => {
					const observation =
						state.observed.find(item => item.skillId === skill.skillId && item.targetId === "agents") ??
						state.observed.find(item => item.skillId === skill.skillId);
					const separate = state.localSkills.find(
						item => item.sharedSkillId === skill.skillId && item.relationship === "exception"
					);
					return (
						<div className={styles.row} key={skill.skillId}>
							<Link className={styles.scopeLink} to={`/skills/${skill.skillId}`}>
								{skill.name} ·{" "}
								{skill.isDeleted ? "Deleted" : skill.isShared === false ? "Sharing stopped" : "Shared"}
							</Link>
							<span>
								{separate ? "Using a computer-specific version" : (observation?.status ?? "Pending")}
							</span>
							{separate && (
								<Link to={`/devices/${deviceId}/local/${separate.skillId}`}>
									View computer-specific skill
								</Link>
							)}
							{observation?.errorCode && (
								<>
									<span role="status">Needs attention</span>
									<details>
										<summary>Delivery details</summary>
										<code>{observation.errorCode}</code>
									</details>
								</>
							)}
						</div>
					);
				})}
			<h4 className={styles.inventoryHeading}>On this computer</h4>
			{state.localSkills.length === 0 && <p className={styles.notice}>No skills reported yet.</p>}
			{state.localSkills
				.filter(
					skill =>
						!skill.sharedSkillId ||
						skill.relationship === "exception" ||
						(skill.relationship === "source" &&
							!library.data.skills.some(
								item => item.skillId === skill.sharedSkillId && !item.isDeleted && item.isShared !== false
							))
				)
				.map(skill => (
					<div className={styles.row} key={skill.skillId}>
						<Link className={styles.scopeLink} to={`/devices/${deviceId}/local/${skill.skillId}`}>
							{skill.name}
						</Link>
						<span>
							{isBuiltin(skill) ? builtinLabel(skill) : "Computer-specific"} · {skill.status}
						</span>
					</div>
				))}
		</section>
	);
}
