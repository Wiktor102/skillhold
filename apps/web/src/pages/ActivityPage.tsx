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
		const day = new Date(change.committedAt).toLocaleDateString([], { dateStyle: "medium" });
		groups.set(day, [...(groups.get(day) ?? []), change]);
	}
	return (
		<div className={styles.page}>
			<header className={styles.header}>
				<h1>Activity</h1>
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
			{[...groups].map(([day, dayChanges]) => (
				<section key={day} className={styles.dayGroup} aria-label={day}>
					<h2 className={styles.dayHeading}>{day}</h2>
					<ul className={styles.list}>
						{dayChanges.map(change => {
							const source = change.sourceDeviceId
								? (devices.data?.devices.find(device => device.deviceId === change.sourceDeviceId)?.name ??
									"Device")
								: change.local
									? (devices.data?.devices.find(device => device.deviceId === change.sourceDeviceId)
											?.name ?? "This device")
									: change.sourceLabel === "owner"
										? "Owner"
										: change.sourceLabel;
							return (
								<li key={change.eventId} className={styles.entry}>
									<time className={styles.entryTime} dateTime={change.committedAt}>
										{new Date(change.committedAt).toLocaleTimeString([], {
											hour: "2-digit",
											minute: "2-digit"
										})}
									</time>
									<div className={styles.entryContent}>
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
													? (localNames.get(`${change.sourceDeviceId}/${change.skillId}`) ??
														"Local skill")
													: (names.get(change.skillId) ?? "Deleted skill")}
											</Link>
											<span className={styles.kindChip}>
												{change.kind === "revision-published" ? "Updated" : change.kind}
											</span>
										</div>
										<div className={styles.entryMeta}>
											<span>{source}</span>
											<details className={styles.revision}>
												<summary>Revision</summary>
												<code>{change.revisionId}</code>
											</details>
										</div>
									</div>
								</li>
							);
						})}
					</ul>
				</section>
			))}
			<section className={styles.delivery} aria-labelledby="delivery-heading">
				<h2 id="delivery-heading" className={styles.sectionHeading}>
					Delivery status
				</h2>
				{devices.data && enrolledDevices.length === 0 ? <p className={styles.notice}>No enrolled devices.</p> : null}
				<div className={styles.deviceList}>
					{deployments.map(({ device, state }) => (
						<section className={styles.device} key={device.deviceId} aria-label={device.name}>
							<header className={styles.deviceHeader}>
								<h3 className={styles.deviceName}>{device.name}</h3>
								<span className={styles.deviceState}>
									{isUnavailable ? lastSeenLabel(device.lastSeenAt) : device.state}
								</span>
							</header>
							{state.desired.length === 0 ? <p className={styles.deviceEmpty}>No skills selected</p> : null}
							<ul className={styles.selectionList}>
								{state.desired.map(selection => {
									const observed = state.observed.find(
										item => item.skillId === selection.skillId && item.targetId === selection.targetId
									);
									const skill = library.data?.skills.find(item => item.skillId === selection.skillId);
									const status = observed?.status ?? "Awaiting report";
									const statusTone = ["applied", "disabled", "coupled", "retained", "local"].includes(
										status
									)
										? styles.statusGood
										: ["failed", "conflict"].includes(status)
											? styles.statusProblem
											: styles.statusPending;
									return (
										<li key={`${selection.targetId}-${selection.skillId}`} className={styles.selection}>
											<div className={styles.selectionMain}>
												<span className={styles.selectionTitle}>
													{names.get(selection.skillId) ?? "Local skill"}
												</span>
												<span className={styles.selectionMode}>
													{selection.enabled ? "Enabled" : "Disabled"}
												</span>
											</div>
											<div className={styles.selectionState}>
												<span className={`${styles.statusDot} ${statusTone}`} aria-hidden="true" />
												<span>
													{status === "Awaiting report"
														? status
														: status
																.replaceAll("-", " ")
																.replace(/^./, first => first.toUpperCase())}
												</span>
												{observed?.errorCode ? (
													<span className={styles.errorCode}>{observed.errorCode}</span>
												) : null}
												<details className={styles.deliveryDetails}>
													<summary>Details</summary>
													<dl>
														<div>
															<dt>Target</dt>
															<dd>{selection.targetId}</dd>
														</div>
														<div>
															<dt>Desired</dt>
															<dd>
																{selection.scope === "shared"
																	? (skill?.revisionId ?? "Unavailable")
																	: "Owned by device"}
															</dd>
														</div>
														<div>
															<dt>Applied</dt>
															<dd>{observed?.appliedRevisionId ?? "None reported"}</dd>
														</div>
													</dl>
												</details>
											</div>
										</li>
									);
								})}
							</ul>
						</section>
					))}
				</div>
			</section>
		</div>
	);
}
