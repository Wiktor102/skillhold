import { Link } from "react-router-dom";
import { CompactListRow, CompactListStatus } from "../components/CompactList";
import { SkillPopover } from "../components/SkillActions";
import { useServerConnection } from "../hooks/useServerConnection";
import styles from "./LibraryPage.module.css";
import type { LibraryRow, LibraryRowWhere, SkillCopy } from "./libraryRows";

export function LibrarySkillRow({
	row,
	librarySearch,
	csrfToken,
	sharing,
	onShare
}: {
	row: LibraryRow;
	/** The filters to return to from the skill's page. */
	librarySearch: string;
	csrfToken: string | null;
	/** The name of the skill being shared. One starts at a time. */
	sharing: string | undefined;
	onShare: (row: LibraryRow, copy: SkillCopy) => void;
}) {
	const { isUnavailable } = useServerConnection();
	const status = sharing === row.name ? { label: "Sharing…" } : row.status;
	const shareable = row.shareable;
	const separate = row.copies.filter(copy => copy.kind === "local");
	const shareBlocked = !shareable
		? null
		: !csrfToken
			? "Sign in again to share this skill"
			: isUnavailable
				? "Sharing is available when the connection returns"
				: !shareable.online
					? `${shareable.device.name} is offline`
					: null;
	return (
		<CompactListRow
			to={row.to}
			linkState={{ librarySearch }}
			title={row.name}
			description={row.description}
			secondary={row.where && <Where row={row} where={row.where} librarySearch={librarySearch} />}
			end={
				status && (
					<span className={styles.statusCell} data-wrap={row.shared?.isDeleted || undefined} title={status.title}>
						<CompactListStatus tone={status.tone}>{status.label}</CompactListStatus>
					</span>
				)
			}
			action={
				shareable ? (
					<button
						type="button"
						className={styles.share}
						disabled={!!shareBlocked || !!sharing}
						title={shareBlocked ?? `Share ${row.name} with all devices`}
						aria-label={`Share ${row.name}`}
						onClick={() => onShare(row, shareable)}
					>
						<span className={styles.pillLabel}>Share</span>
					</button>
				) : separate.length >= (row.shared ? 1 : 2) ? (
					<Copies row={row} separate={separate} librarySearch={librarySearch} />
				) : null
			}
		/>
	);
}

function Where({ row, where, librarySearch }: { row: LibraryRow; where: LibraryRowWhere; librarySearch: string }) {
	const synced = !!row.shared && !row.shared.isDeleted;
	return (
		<span className={styles.where} data-kind={synced ? "shared" : "local"} title={where.title}>
			{synced ? <SyncedIcon /> : <ComputerIcon />}
			<span className={styles.whereLabel}>
				{where.linked ? (
					<>
						{where.linked.length === 1 && "Only "}
						{where.linked.map((copy, index) => (
							<span key={copy.device.deviceId}>
								{index > 0 && ", "}
								<Link
									to={copy.to}
									state={{ librarySearch }}
									aria-label={`${row.name} on ${copy.device.name}`}
								>
									{copy.device.name}
								</Link>
							</span>
						))}
					</>
				) : (
					where.label
				)}
			</span>
			{!where.linked && where.title && where.label !== where.title && (
				<span className="visually-hidden">: {where.title}</span>
			)}
		</span>
	);
}

/** Rows the name alone cannot open in full list every copy, with the folder that tells same-device copies apart. */
function Copies({ row, separate, librarySearch }: { row: LibraryRow; separate: SkillCopy[]; librarySearch: string }) {
	return (
		<div className={styles.copies}>
			<SkillPopover label={`Copies of ${row.name}`} triggerContent={<span className={styles.pillLabel}>Copies</span>}>
				{row.shared && (
					<Link to={`/skills/${row.shared.skillId}`} state={{ librarySearch }}>
						<SyncedIcon />
						<strong>Shared skill</strong>
					</Link>
				)}
				{separate.map(copy => (
					<Link key={copy.to} to={copy.to} state={{ librarySearch }}>
						<ComputerIcon />
						<span>
							<strong>{copy.device.name}</strong>{" "}
							{copy.local?.location && <code className={styles.location}>{copy.local.location}</code>}
						</span>
					</Link>
				))}
			</SkillPopover>
		</div>
	);
}

function SyncedIcon() {
	return (
		<svg className={styles.whereIcon} aria-hidden="true" focusable="false" viewBox="0 0 24 24">
			<path d="M20 11a8 8 0 0 0-14.3-4.9L4 8m0-4v4h4M4 13a8 8 0 0 0 14.3 4.9L20 16m0 4v-4h-4" />
		</svg>
	);
}

function ComputerIcon() {
	return (
		<svg className={styles.whereIcon} aria-hidden="true" focusable="false" viewBox="0 0 24 24">
			<rect x="3" y="4.5" width="18" height="12" rx="2" />
			<path d="M12 16.5v3.5m-4 0h8" />
		</svg>
	);
}
