import { deploymentNeedsAttention } from "../api/deploymentStatus";
import { builtinLabel, isBuiltin } from "../api/skillLabels";
import { useQuery } from "@tanstack/react-query";
import { useEffect } from "react";
import { Link } from "react-router-dom";
import { deploymentQuery, libraryQuery } from "../api/queries";
import { describeApiError, ApiRequestError, isNetworkError } from "../api/request";
import { useServerConnection } from "../hooks/useServerConnection";
import styles from "./DeviceDeployments.module.css";

export function DeviceDeployments({
	deviceId,
	onSessionExpired
}: {
	deviceId: string;
	csrfToken: string | null;
	revoked: boolean;
	onSessionExpired?: () => void;
}) {
	const inventory = useQuery({ ...deploymentQuery(deviceId), refetchInterval: 30_000 });
	const { isUnavailable } = useServerConnection();
	const library = useQuery(libraryQuery(true));
	useEffect(() => {
		if ([inventory.error, library.error].some(error => error instanceof ApiRequestError && error.status === 401))
			onSessionExpired?.();
	}, [inventory.error, library.error, onSessionExpired]);
	const error = [inventory.error, library.error].find(error => error && !isNetworkError(error));
	const errorNotice = error ? (
		<p role="alert">
			{describeApiError(error)}{" "}
			<button
				onClick={() => {
					void inventory.refetch();
					void library.refetch();
				}}
			>
				Retry inventory
			</button>
		</p>
	) : null;
	const state = inventory.data;
	const savedLibrary = library.data;
	if (!state || !savedLibrary) {
		if (errorNotice) return errorNotice;
		return !isUnavailable && (inventory.isPending || library.isPending) ? <p role="status">Loading inventory…</p> : null;
	}
	const sharedSkills = savedLibrary.skills.filter(
		skill =>
			(!skill.isDeleted && skill.isShared !== false) ||
			state.observed.some(item => item.skillId === skill.skillId && deploymentNeedsAttention(item)) ||
			state.localSkills.some(
				item => item.sharedSkillId === skill.skillId && (item.status === "conflict" || item.status === "invalid")
			)
	);
	const localSkills = state.localSkills.filter(
		skill =>
			!skill.sharedSkillId ||
			skill.relationship === "exception" ||
			(skill.relationship === "source" &&
				!savedLibrary.skills.some(
					item => item.skillId === skill.sharedSkillId && !item.isDeleted && item.isShared !== false
				))
	);

	return (
		<section className={styles.panel} aria-label="Computer skills">
			{errorNotice}
			<details className={styles.disclosure}>
				<summary className={styles.inventoryHeading}>Shared skills ({sharedSkills.length})</summary>
				{sharedSkills.length === 0 && <p className={styles.notice}>No shared skills to display.</p>}
				{sharedSkills.map(skill => {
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
							{deploymentNeedsAttention(observation) && <span role="status">Needs attention</span>}
							{observation?.errorCode && (
								<details>
									<summary>Delivery details</summary>
									<code>{observation.errorCode}</code>
								</details>
							)}
						</div>
					);
				})}
			</details>
			<details className={styles.disclosure}>
				<summary className={styles.inventoryHeading}>On this computer ({localSkills.length})</summary>
				{localSkills.length === 0 && (
					<p className={styles.notice}>
						{state.lastReportedAt
							? "No computer-specific or built-in skills to display."
							: "Waiting for the first inventory."}
					</p>
				)}
				{localSkills.map(skill => (
					<div className={styles.row} key={skill.skillId}>
						<Link className={styles.scopeLink} to={`/devices/${deviceId}/local/${skill.skillId}`}>
							{skill.name}
						</Link>
						<span>
							{isBuiltin(skill) ? builtinLabel(skill) : "Computer-specific"} ·{" "}
							{skill.status === "available" ? "Present in last inventory" : skill.status}
						</span>
					</div>
				))}
			</details>
		</section>
	);
}
