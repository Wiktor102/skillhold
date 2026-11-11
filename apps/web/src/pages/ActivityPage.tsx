import { useQueries, useQuery } from "@tanstack/react-query";
import { useEffect } from "react";
import { Link } from "react-router-dom";
import { recentChangesQuery, localActivityQuery, deploymentQuery, libraryQuery, devicesQuery } from "../api/queries";
import { ApiRequestError, describeApiError, isNetworkError } from "../api/request";
import { useServerConnection } from "../hooks/useServerConnection";
import { lastSeenLabel } from "../components/lastSeenLabel";
import styles from "./ActivityPage.module.css";
export function ActivityPage({ onSessionExpired }: { csrfToken: string | null; onSessionExpired?: () => void }) {
	const { isUnavailable } = useServerConnection();
	const library = useQuery(libraryQuery());
	const devices = useQuery(devicesQuery);
	const changes = useQuery(recentChangesQuery);
	const localActivity = useQuery(localActivityQuery);
	const enrolledDevices = devices.data?.devices.filter(device => !device.revokedAt) ?? [];
	const deploymentQueries = useQueries({ queries: enrolledDevices.map(device => deploymentQuery(device.deviceId)) });
	const queries = [library, devices, changes, localActivity, ...deploymentQueries];
	const error = queries.find(query => query.error && !isNetworkError(query.error))?.error;
	const loading = queries.some(query => query.isPending);
	const deployments = enrolledDevices.flatMap((device, index) => {
		const state = deploymentQueries[index]?.data;
		return state ? [{ device, state }] : [];
	});
	useEffect(() => {
		if (error instanceof ApiRequestError && error.status === 401) onSessionExpired?.();
	}, [error, onSessionExpired]);
	const names = new Map(library.data?.skills.map(skill => [skill.skillId, skill.name]));
	const localNames = new Map(
		deployments.flatMap(({ device, state }) =>
			state.localSkills.map(skill => [`${device.deviceId}/${skill.skillId}`, skill.name])
		)
	);
	const entries = [
		...(changes.data?.changes ?? []).map(change => ({
			...change,
			local: false,
			sourceDeviceId: String(change.source).startsWith("device:") ? String(change.source).slice(7) : null,
			sourceLabel: String(change.source)
		})),
		...(localActivity.data?.activities ?? []).map(change => ({
			...change,
			local: true,
			kind: "Local edit",
			sourceLabel: "Source device"
		}))
	].sort((a, b) => Date.parse(b.committedAt) - Date.parse(a.committedAt));
	const groups = new Map<string, typeof entries>();
	for (const change of entries) {
		const day = new Date(change.committedAt).toLocaleDateString();
		groups.set(day, [...(groups.get(day) ?? []), change]);
	}
	return (
		<div className={styles.page}>
			<header className={styles.header}>
				<div>
					<h1>Activity</h1>
				</div>
				<button
					className={styles.refreshButton}
					disabled={isUnavailable}
					onClick={() => void Promise.all(queries.map(query => query.refetch()))}
				>
					Refresh
				</button>
			</header>
			{loading && !isUnavailable ? (
				<p role="status" className={styles.notice}>
					Loading activity...
				</p>
			) : null}
			{error && !isNetworkError(error) ? (
				<p role="alert" className={styles.error}>
					{describeApiError(error)}
				</p>
			) : null}
			{!isUnavailable && !loading && !error && groups.size === 0 ? (
				<p className={styles.notice}>
					No changes yet. <Link to="/library">Open library</Link>
				</p>
			) : null}
			{[...groups].map(([day, changes]) => (
				<section key={day} className={styles.dayGroup} aria-label={day}>
					<h2 className={styles.dayHeading}>{day}</h2>
					<ul className={styles.list}>
						{changes.map(change => (
							<li key={change.eventId} className={styles.entry}>
								<div className={styles.entryTop}>
									<Link
										className={styles.entryLink}
										to={
											change.local
												? `/devices/${change.sourceDeviceId}/local/${change.skillId}`
												: `/skills/${change.skillId}`
										}
									>
										{change.local
											? (localNames.get(`${change.sourceDeviceId}/${change.skillId}`) ?? "Local skill")
											: (names.get(change.skillId) ?? "Deleted skill")}
									</Link>
									<span className={styles.kindChip}>{change.kind}</span>
								</div>
								<small className={styles.entryMeta}>
									{new Date(change.committedAt).toLocaleTimeString()} ·{" "}
									{change.sourceDeviceId
										? (devices.data?.devices.find(device => device.deviceId === change.sourceDeviceId)
												?.name ?? "Source device")
										: change.sourceLabel}
								</small>
								<details className={styles.revision}>
									<summary>Revision details</summary>
									<p>
										Saved revision <code>{change.revisionId}</code>
									</p>
								</details>
							</li>
						))}
					</ul>
				</section>
			))}
			<section className={styles.delivery} aria-label="Current delivery">
				<h2 className={styles.dayHeading}>Current delivery</h2>
				{devices.data && enrolledDevices.length === 0 ? <p className={styles.notice}>No enrolled devices.</p> : null}
				{deployments.map(({ device, state }) => (
					<section className={styles.deviceCard} key={device.deviceId}>
						<h3 className={styles.deviceName}>
							{device.name}{" "}
							<span className={styles.deviceState}>
								{isUnavailable ? lastSeenLabel(device.lastSeenAt) : device.state}
							</span>
						</h3>
						{state.desired.length === 0 ? <p className={styles.notice}>No delivery reported.</p> : null}
						{state.desired.map(selection => {
							const observed = state.observed.find(
								item => item.skillId === selection.skillId && item.targetId === selection.targetId
							);
							const skill = library.data?.skills.find(item => item.skillId === selection.skillId);
							return (
								<div key={`${selection.targetId}-${selection.skillId}`} className={styles.selection}>
									<p className={styles.selectionTitle}>
										{names.get(selection.skillId) ?? "Local skill"}
										<span
											className={`${styles.statusChip} ${selection.enabled ? styles.statusOn : styles.statusOff}`}
										>
											{selection.enabled ? "Enabled" : "Disabled"}
										</span>
									</p>
									<p className={styles.selectionStatus}>
										<span className={styles.statusChip}>{observed?.status ?? "Awaiting report"}</span>
										{observed?.errorCode ? ` · ${observed.errorCode}` : ""}
									</p>
									<details className={styles.revision}>
										<summary>Delivery details</summary>
										<p>Target: {selection.targetId}</p>
										<p>
											Desired revision{" "}
											{selection.scope === "shared"
												? (skill?.revisionId ?? "Unavailable")
												: "Owned by device"}
										</p>
										<p>Applied revision {observed?.appliedRevisionId ?? "None reported"}</p>
									</details>
								</div>
							);
						})}
					</section>
				))}
			</section>
		</div>
	);
}
