import type { components } from "@skillhold/api-client";
import { useQuery } from "@tanstack/react-query";
import { useEffect, useState, type ReactNode } from "react";
import { Link } from "react-router-dom";
import { useComputerInventory } from "../hooks/useComputerInventory";
import { conflictsQuery, recentChangesQuery, localActivityQuery } from "../api/queries";
import { ApiRequestError, describeApiError, isNetworkError } from "../api/request";
import { useServerConnection } from "../hooks/useServerConnection";
import { CompactList, CompactListGroup, CompactListRow } from "../components/CompactList";
import styles from "./ActivityPage.module.css";

type Change = components["schemas"]["LibraryChange"];
type Entry = { id: string; at: Date; sentence: ReactNode; action?: ReactNode };

const you = "You";

/** The person or device behind a change. Null when the server recorded no source this page knows. */
function actorOf(source: string | null | undefined, deviceName: (id: string) => string) {
	if (source?.startsWith("device:")) return deviceName(source.slice("device:".length));
	// Restores, imports and conflict choices only happen in the dashboard.
	return source && ["owner", "restore", "archive-import", "conflict-resolution"].includes(source) ? you : null;
}

/** Shared changes as sentences, newest first. */
function describeChanges(changes: Change[], openConflicts: Set<string>, deviceName: (id: string) => string): Entry[] {
	// Who last changed each shared skill, to name the other side when two edits collide.
	const lastActor = new Map<string, string | null>();
	const seenRevisions = new Set<string>();
	return [...changes]
		.sort((a, b) => Number(a.cursor) - Number(b.cursor))
		.map(change => {
			const { kind, skillId, revisionId, source, previousSkillName } = change;
			const author = actorOf(source, deviceName);
			// Settling a conflict can leave the shared version as it was, so its author may be someone else.
			const actor = kind === "conflict-resolved" ? you : author;
			const other = lastActor.get(skillId);
			// Settling a conflict can log a revision again, so only its first entry says how it came about.
			const created = !!source && !previousSkillName && !seenRevisions.has(revisionId);
			seenRevisions.add(revisionId);
			if (kind !== "conflict-detected") lastActor.set(skillId, author);

			const name = change.skillName ?? "a skill";
			const skill = <Link to={`/skills/${skillId}`}>{name}</Link>;
			const who = actor === you ? you : <b>{actor ?? "Someone"}</b>;
			const seeChanges = (
				<Link to={`/skills/${skillId}?revision=${revisionId}`} aria-label={`See changes to ${name}`}>
					See changes
				</Link>
			);
			const entry = { id: change.eventId, at: new Date(change.committedAt) };
			switch (kind) {
				case "revision-published":
					if (source === "restore") return { ...entry, sentence: <>You restored {skill}</> };
					if (source === "archive-import") return { ...entry, sentence: <>You imported {skill}</> };
					if (created)
						return {
							...entry,
							// A device only publishes a new skill after someone starts sharing it from the dashboard.
							sentence: source?.startsWith("device:") ? (
								<>
									You started sharing {skill} from {who}
								</>
							) : (
								<>
									{who} created {skill}
								</>
							)
						};
					return {
						...entry,
						sentence:
							previousSkillName && previousSkillName !== change.skillName ? (
								<>
									{who} renamed <b>{previousSkillName}</b> to {skill}
								</>
							) : (
								<>
									{who} {actor === you ? "edited" : "changed"} {skill}
								</>
							),
						action: seeChanges
					};
				case "skill-deleted":
					return {
						...entry,
						sentence: (
							<>
								{who} deleted {skill}
							</>
						)
					};
				case "conflict-detected":
					return {
						...entry,
						sentence: (
							<>
								{who} changed {skill}{" "}
								{other && other === actor ? (
									"in two places at once"
								) : (
									<>
										at the same time as {other === you ? "you" : other ? <b>{other}</b> : "another edit"}
									</>
								)}
							</>
						),
						action: openConflicts.has(revisionId) ? (
							<Link to={`/skills/${skillId}`} aria-label={`Choose version of ${name}`}>
								Choose version
							</Link>
						) : undefined
					};
				case "conflict-resolved":
					return {
						...entry,
						sentence:
							created && source === "conflict-resolution" ? (
								<>You kept both versions and saved one as {skill}</>
							) : (
								<>You resolved the conflict in {skill}</>
							)
					};
				default:
					return { ...entry, sentence: <>{skill} was updated</> };
			}
		})
		.reverse();
}

function dayLabel(date: Date) {
	const today = new Date();
	const yesterday = new Date(today.getFullYear(), today.getMonth(), today.getDate() - 1);
	if (date.toDateString() === today.toDateString()) return "Today";
	if (date.toDateString() === yesterday.toDateString()) return "Yesterday";
	return date.toLocaleDateString([], {
		day: "numeric",
		month: "long",
		year: date.getFullYear() === today.getFullYear() ? undefined : "numeric"
	});
}

export function ActivityPage({ onSessionExpired }: { csrfToken: string | null; onSessionExpired?: () => void }) {
	const { isUnavailable } = useServerConnection();
	const { devices, computers } = useComputerInventory();
	const changes = useQuery(recentChangesQuery);
	const localActivity = useQuery(localActivityQuery);
	const conflicts = useQuery(conflictsQuery);
	const queries = [devices, changes, localActivity, conflicts, ...computers.map(item => item.inventory)];
	const error = queries.find(query => query.error && !isNetworkError(query.error))?.error;
	const loading = queries.some(query => query.isPending);
	useEffect(() => {
		if (error instanceof ApiRequestError && error.status === 401) onSessionExpired?.();
	}, [error, onSessionExpired]);

	// Renders again when the date changes, so "Today" stays true on a page left open overnight.
	const [, setDate] = useState(() => new Date().toDateString());
	useEffect(() => {
		const timer = setInterval(() => setDate(new Date().toDateString()), 60_000);
		return () => clearInterval(timer);
	}, []);

	const deviceNames = new Map(devices.data?.devices.map(device => [device.deviceId, device.name]));
	// A device is only known to be gone once the list has loaded.
	const deviceName = (id: string) => deviceNames.get(id) ?? (devices.data ? "A removed device" : "A device");
	const localNames = new Map(
		computers.flatMap(({ device, inventory }) =>
			(inventory.data?.localSkills ?? []).map(skill => [`${device.deviceId}/${skill.skillId}`, skill.name])
		)
	);
	// The two lists load separately, so a logged resolution overrules an older list of open conflicts.
	const resolved = new Set(changes.data?.changes.map(change => change.conflictId));
	const open = conflicts.data?.conflicts.filter(conflict => !resolved.has(conflict.conflictId));
	const entries: Entry[] = [
		...describeChanges(
			changes.data?.changes ?? [],
			new Set(open?.map(conflict => conflict.incomingRevisionId)),
			deviceName
		),
		// Skills that live on one device are recorded only when someone edits them from the dashboard.
		...(localActivity.data?.activities ?? []).map(({ eventId, committedAt, sourceDeviceId, skillId }) => {
			const name = localNames.get(`${sourceDeviceId}/${skillId}`);
			return {
				id: eventId,
				at: new Date(committedAt),
				sentence: (
					<>
						You edited{" "}
						{name ? <Link to={`/devices/${sourceDeviceId}/local/${skillId}`}>{name}</Link> : "a skill"} on{" "}
						<b>{deviceNames.get(sourceDeviceId) ?? (devices.data ? "a removed device" : "a device")}</b>
					</>
				)
			};
		})
	].sort((a, b) => b.at.getTime() - a.at.getTime());
	const days = new Map<string, Entry[]>();
	for (const entry of entries) {
		const day = dayLabel(entry.at);
		days.set(day, [...(days.get(day) ?? []), entry]);
	}

	return (
		<div className={styles.page}>
			<h1>Activity</h1>
			{loading && !isUnavailable ? (
				<p role="status" className={styles.notice}>
					Loading activity…
				</p>
			) : null}
			{error ? (
				<p role="alert" className={styles.error}>
					{describeApiError(error)}{" "}
					<button
						type="button"
						onClick={() =>
							void Promise.all(queries.filter(query => query.isError).map(query => query.refetch()))
						}
					>
						Retry
					</button>
				</p>
			) : null}
			{!isUnavailable && !loading && !error && entries.length === 0 ? (
				<p className={styles.notice}>
					No changes yet. <Link to="/">Open library</Link>
				</p>
			) : null}
			{!loading && entries.length > 0 ? (
				<div>
					{[...days].map(([day, dayEntries]) => (
						<CompactListGroup key={day} title={day}>
							<CompactList aligned className={styles.entries}>
								{dayEntries.map(entry => (
									<CompactListRow
										key={entry.id}
										title={entry.sentence}
										secondary={
											<time dateTime={entry.at.toISOString()}>
												{entry.at.toLocaleTimeString([], { hour: "2-digit", minute: "2-digit" })}
											</time>
										}
										action={entry.action}
									/>
								))}
							</CompactList>
						</CompactListGroup>
					))}
				</div>
			) : null}
		</div>
	);
}
