import { useEffect, useRef } from "react";
import { useQuery } from "@tanstack/react-query";
import type { DeviceSummary } from "../api/devices";
import { exportUrl } from "../api/library";
import { snapshotQuery } from "../api/queries";
import { describeApiError, isNetworkError } from "../api/request";
import { describeRevision, revisionTime, sourceAction, sourceName, type Revision } from "../api/revisionSource";
import { useServerConnection } from "../hooks/useServerConnection";
import { ComparisonViewToggle, VersionComparison } from "./VersionComparison";
import styles from "./SkillHistory.module.css";

export function SkillHistory({
	skillId,
	name,
	revisionId,
	revisions,
	devices,
	error,
	canRestore,
	opened,
	onOpen,
	onRestore
}: {
	skillId: string;
	name: string | undefined;
	revisionId: string | undefined;
	revisions: Revision[] | undefined;
	devices: DeviceSummary[] | undefined;
	error: unknown;
	canRestore: boolean;
	/** The version whose changes are shown. `linked` marks one opened from another page. */
	opened: { revisionId: string; linked: boolean } | null;
	onOpen: (revisionId: string | null) => void;
	onRestore: (revisionId: string) => void;
}) {
	const { isUnavailable } = useServerConnection();
	const heading = useRef<HTMLHeadingElement>(null);
	const linkedRow = useRef<HTMLLIElement>(null);
	const linked = opened?.linked ? opened : null;
	useEffect(() => {
		const row = linked ? linkedRow.current : null;
		(row ?? heading.current)?.focus({ preventScroll: !!row });
		row?.scrollIntoView?.({ block: "start" });
	}, [linked]);
	return (
		<section className={styles.history} aria-label="History">
			<header>
				<h2 ref={heading} tabIndex={-1}>
					History
				</h2>
				{opened && <ComparisonViewToggle />}
			</header>
			{!revisions && !error && <p className={styles.note}>Loading history…</p>}
			{!!error && !isNetworkError(error) && (
				<p role="alert" className={styles.note}>
					{describeApiError(error)}
				</p>
			)}
			<ul>
				{revisions?.map(revision => {
					const current = revision.revisionId === revisionId;
					const open = opened?.revisionId === revision.revisionId;
					const label = `${sourceName(revision.source, devices)}, ${revisionTime(revision.createdAt)}`;
					return (
						<li
							key={revision.revisionId}
							ref={open ? linkedRow : undefined}
							tabIndex={-1}
							aria-current={current || undefined}
						>
							<div className={styles.summary}>
								<strong>{sourceName(revision.source, devices)}</strong>
								{current && <span className={styles.current}>Current</span>}
								<span className={styles.detail}>
									{sourceAction(revision)} · {revisionTime(revision.createdAt)}
									{revision.name !== name && ` · named ${revision.name}`}
								</span>
							</div>
							<button
								type="button"
								aria-expanded={open}
								aria-label={`${open ? "Hide" : "See"} changes: ${label}`}
								onClick={() => onOpen(open ? null : revision.revisionId)}
							>
								{open ? "Hide changes" : "See changes"}
							</button>
							<a
								href={
									isUnavailable || revision.isTombstone
										? undefined
										: exportUrl(skillId, revision.revisionId)
								}
								aria-disabled={isUnavailable || revision.isTombstone || undefined}
								aria-label={`Export: ${label}`}
							>
								Export
							</a>
							<button
								type="button"
								disabled={!canRestore || revision.isTombstone || current}
								aria-label={`Restore: ${label}`}
								onClick={() => onRestore(revision.revisionId)}
							>
								Restore
							</button>
							{open && (
								<VersionChanges
									skillId={skillId}
									revision={revision}
									previous={revisions.find(item => item.revisionId === revision.parentRevisionId)}
									devices={devices}
								/>
							)}
						</li>
					);
				})}
			</ul>
		</section>
	);
}

/** What one version changed, compared with the version it was made from. */
function VersionChanges({
	skillId,
	revision,
	previous,
	devices
}: {
	skillId: string;
	revision: Revision;
	previous: Revision | undefined;
	devices: DeviceSummary[] | undefined;
}) {
	const { isUnavailable } = useServerConnection();
	const after = useQuery(snapshotQuery(skillId, revision.revisionId));
	const before = useQuery({ ...snapshotQuery(skillId, previous?.revisionId ?? ""), enabled: !!previous });
	const failed = [after, before].find(query => query.isError && !isNetworkError(query.error));
	return (
		<div className={styles.changes}>
			{failed ? (
				<p role="alert" className={styles.note}>
					Couldn't load this version. {describeApiError(failed.error)}{" "}
					<button type="button" onClick={() => void failed.refetch()}>
						Retry
					</button>
				</p>
			) : !after.data || (previous && !before.data) ? (
				<p role="status" className={styles.note}>
					{isUnavailable ? "The changes will load when the connection returns." : "Loading changes…"}
				</p>
			) : (
				<VersionComparison
					left={{
						name: "Before",
						detail: previous && describeRevision(previous, devices),
						only: "removed",
						tone: "before",
						snapshot: before.data ?? null
					}}
					right={{
						name: "After",
						detail: describeRevision(revision, devices),
						only: "added",
						tone: "other",
						snapshot: after.data
					}}
				/>
			)}
		</div>
	);
}
