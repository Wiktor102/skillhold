import { useQueries, useQuery } from "@tanstack/react-query";
import { useEffect, type KeyboardEvent } from "react";
import { Link, useSearchParams } from "react-router-dom";
import { deliveryLabel, deploymentNeedsAttention } from "../api/deploymentStatus";
import { recentChangesQuery, localActivityQuery, deploymentQuery, libraryQuery, devicesQuery } from "../api/queries";
import { ApiRequestError, describeApiError, isNetworkError } from "../api/request";
import { useServerConnection } from "../hooks/useServerConnection";
import { CompactList, CompactListGroup, CompactListRow, CompactListStatus } from "../components/CompactList";
import { lastSeenLabel } from "../components/lastSeenLabel";
import styles from "./ActivityPage.module.css";

const tabs = [
	{ id: "history", label: "History" },
	{ id: "delivery", label: "Delivery" }
] as const;
type ActivityView = (typeof tabs)[number]["id"];

export function ActivityPage({ onSessionExpired }: { csrfToken: string | null; onSessionExpired?: () => void }) {
	const [searchParams, setSearchParams] = useSearchParams();
	const view = searchParams.get("view") === "delivery" ? "delivery" : "history";
	function selectView(next: ActivityView) {
		if (next !== view) setSearchParams(next === "history" ? {} : { view: next });
	}
	function onTabKeyDown(event: KeyboardEvent<HTMLDivElement>) {
		let next: ActivityView;
		switch (event.key) {
			case "ArrowLeft":
			case "ArrowRight":
				next = view === "history" ? "delivery" : "history";
				break;
			case "Home":
				next = "history";
				break;
			case "End":
				next = "delivery";
				break;
			default:
				return;
		}
		event.preventDefault();
		event.currentTarget.querySelector<HTMLButtonElement>(`#activity-${next}-tab`)?.focus();
		selectView(next);
	}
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
	const skills = new Map(library.data?.skills.map(skill => [skill.skillId, skill]));
	const delivery = deployments
		.map(({ device, state }) => {
			const observations = new Map(state.observed.map(item => [`${item.targetId}/${item.skillId}`, item]));
			const rows = state.desired.map(selection => {
				const observed = observations.get(`${selection.targetId}/${selection.skillId}`);
				return { selection, observed, needsAttention: deploymentNeedsAttention(observed) };
			});
			return { device, rows, needsAttention: rows.some(row => row.needsAttention) };
		})
		.sort((a, b) => Number(b.needsAttention) - Number(a.needsAttention));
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
			<div className={styles.tabs} role="tablist" aria-label="Activity views" onKeyDown={onTabKeyDown}>
				{tabs.map(({ id, label }) => (
					<button
						key={id}
						id={`activity-${id}-tab`}
						type="button"
						role="tab"
						aria-selected={id === view}
						aria-controls={`activity-${id}-panel`}
						tabIndex={id === view ? 0 : -1}
						onClick={() => selectView(id)}
					>
						{label}
					</button>
				))}
			</div>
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
			<section
				id="activity-history-panel"
				role="tabpanel"
				aria-labelledby="activity-history-tab"
				tabIndex={0}
				hidden={view !== "history"}
			>
				{!isUnavailable && !loading && !error && groups.size === 0 ? (
					<p className={styles.notice}>
						No changes yet. <Link to="/library">Open library</Link>
					</p>
				) : null}
				{groups.size > 0 ? (
					<div>
						{[...groups].map(([day, dayChanges]) => (
							<CompactListGroup key={day} title={day}>
								<CompactList>
									{dayChanges.map(change => {
										const source = change.sourceDeviceId
											? (devices.data?.devices.find(
													device => device.deviceId === change.sourceDeviceId
												)?.name ?? "Device")
											: change.local
												? (devices.data?.devices.find(
														device => device.deviceId === change.sourceDeviceId
													)?.name ?? "This device")
												: change.sourceLabel === "owner"
													? "Owner"
													: change.sourceLabel;
										return (
											<CompactListRow
												key={change.eventId}
												title={
													<Link
														to={
															change.local
																? `/devices/${change.sourceDeviceId}/local/${change.skillId}`
																: `/skills/${change.skillId}`
														}
													>
														{change.local
															? (localNames.get(
																	`${change.sourceDeviceId}/${change.skillId}`
																) ?? "Local skill")
															: (skills.get(change.skillId)?.name ?? "Deleted skill")}
													</Link>
												}
												description={
													<div className={styles.entryMetadata}>
														<span>{source}</span>
														<details className={styles.revision}>
															<summary>Revision</summary>
															<code>{change.revisionId}</code>
														</details>
													</div>
												}
												secondary={
													<time className={styles.entryTime} dateTime={change.committedAt}>
														{new Date(change.committedAt).toLocaleTimeString([], {
															hour: "2-digit",
															minute: "2-digit"
														})}
													</time>
												}
												end={
													<CompactListStatus>
														{change.kind === "revision-published" ? "Updated" : change.kind}
													</CompactListStatus>
												}
											/>
										);
									})}
								</CompactList>
							</CompactListGroup>
						))}
					</div>
				) : null}
			</section>
			<section
				id="activity-delivery-panel"
				role="tabpanel"
				aria-labelledby="activity-delivery-tab"
				tabIndex={0}
				hidden={view !== "delivery"}
			>
				{devices.data && enrolledDevices.length === 0 ? <p className={styles.notice}>No enrolled devices.</p> : null}
				{delivery.length > 0 ? (
					<div>
						{delivery.map(({ device, rows, needsAttention }) => (
							<CompactListGroup
								key={device.deviceId}
								title={device.name}
								meta={
									<>
										<span className={styles.deviceState}>
											{isUnavailable ? lastSeenLabel(device.lastSeenAt) : device.state}
										</span>
										{needsAttention ? (
											<span className={styles.attention}> · Needs attention</span>
										) : null}
									</>
								}
							>
								{rows.length === 0 ? (
									<p className={styles.deviceEmpty}>No skills selected</p>
								) : (
									<CompactList>
										{rows.map(({ selection, observed, needsAttention }) => {
											const skill = skills.get(selection.skillId);
											const keepLocal = selection.action === "keep-local";
											const status = observed?.status ?? "Awaiting report";
											const recoveryLabel =
												status === "conflict" ? "Resolve conflict" : "Review delivery issue";
											const statusTone = [
												"applied",
												"disabled",
												"coupled",
												"retained",
												"local"
											].includes(status)
												? "good"
												: ["failed", "conflict"].includes(status)
													? "danger"
													: "warning";
											return (
												<CompactListRow
													key={`${selection.targetId}-${selection.skillId}`}
													title={skill?.name ?? "Local skill"}
													description={
														<div className={styles.rowControls}>
															{needsAttention &&
															selection.scope === "shared" &&
															selection.targetId === "agents" &&
															skill ? (
																<Link
																	className={styles.recovery}
																	to={`/skills/${selection.skillId}#computer-${device.deviceId}`}
																	aria-label={`${recoveryLabel} for ${skill.name} on ${device.name}`}
																>
																	{recoveryLabel}
																</Link>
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
																			{keepLocal
																				? "Computer-specific version"
																				: selection.scope === "shared"
																					? (skill?.revisionId ?? "Unavailable")
																					: "Owned by device"}
																		</dd>
																	</div>
																	<div>
																		<dt>Applied</dt>
																		<dd>
																			{observed?.appliedRevisionId ?? "None reported"}
																		</dd>
																	</div>
																	{observed?.errorCode ? (
																		<div>
																			<dt>Code</dt>
																			<dd>{observed.errorCode}</dd>
																		</div>
																	) : null}
																</dl>
															</details>
														</div>
													}
													secondary={
														keepLocal ? "Keep local" : selection.enabled ? "Enabled" : "Disabled"
													}
													end={
														<CompactListStatus tone={statusTone}>
															{deliveryLabel(status).replace(/^./, first =>
																first.toUpperCase()
															)}
														</CompactListStatus>
													}
												/>
											);
										})}
									</CompactList>
								)}
							</CompactListGroup>
						))}
					</div>
				) : null}
			</section>
		</div>
	);
}
