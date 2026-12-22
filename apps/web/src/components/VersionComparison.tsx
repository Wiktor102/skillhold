import { Fragment, useMemo, useState, type CSSProperties, type ReactNode } from "react";
import type { LibraryFileInput, LibrarySnapshot } from "../api/library";
import { compareVersions, fileSize, type ComparedFile, type ComparedLine } from "../editor/compareVersions";
import styles from "./VersionComparison.module.css";

// Longer comparisons open on request, so the choice under them stays within reach.
const previewRows = 40;

export type ComparedVersion = {
	title: string;
	detail?: string;
	/** Null when there is no such version, for example before a skill's first one. */
	snapshot: LibrarySnapshot | null;
	action?: ReactNode;
};

const lines = (count: number) => `${count} ${count === 1 ? "line" : "lines"}`;

function summarize(file: ComparedFile, side: "left" | "right") {
	const version = file[side];
	if (!version) return "Not in this version";
	const notes = [];
	if (!file.rows) notes.push(`Binary file, ${fileSize(version)}`);
	else if (!file.left || !file.right) notes.push("Only in this version");
	else if (file.changedLines) {
		const own = file.rows.filter(row => !("unchanged" in row) && row[side]?.changed).length;
		notes.push(own ? `${lines(own)} differ${own === 1 ? "s" : ""}` : `${lines(file.changedLines)} missing`);
	} else if (file.left.contentBase64 !== file.right.contentBase64) notes.push("Only line endings differ");
	if (file.executableChanged) notes.push(version.isExecutable ? "Executable" : "Not executable");
	return notes.join(" · ");
}

function Line({ line }: { line: ComparedLine | undefined }) {
	if (!line) return <div className={styles.absent} aria-hidden="true" />;
	return (
		<div className={styles.line} data-changed={line.changed || undefined}>
			{line.segments.map((segment, index) =>
				segment.changed ? <mark key={index}>{segment.text}</mark> : <Fragment key={index}>{segment.text}</Fragment>
			)}
		</div>
	);
}

function VersionFile({
	file,
	side,
	expanded,
	onExpand
}: {
	file: ComparedFile;
	side: "left" | "right";
	expanded: boolean;
	onExpand: () => void;
}) {
	const version: LibraryFileInput | undefined = file[side];
	const rows = file.rows ?? [];
	return (
		<>
			<div className={styles.file}>
				<h4>{file.path}</h4>
				<span>{summarize(file, side)}</span>
				{version && !file.rows && (
					<a
						download={file.path.split("/").at(-1)}
						href={`data:application/octet-stream;base64,${version.contentBase64}`}
					>
						Download
					</a>
				)}
			</div>
			{rows.slice(0, expanded ? undefined : previewRows).map((row, index) =>
				"unchanged" in row ? (
					<div key={index} className={styles.unchanged}>
						{row.unchanged} unchanged lines
					</div>
				) : (
					<Line key={index} line={row[side]} />
				)
			)}
			{rows.length > previewRows && !expanded && (
				<div className={styles.more}>
					<button type="button" onClick={onExpand}>
						Show {lines(rows.length - previewRows)} more
					</button>
				</div>
			)}
		</>
	);
}

/**
 * Two versions of a skill side by side, showing only what differs. Both columns share their row tracks, so lines,
 * file names and actions stay level however the text wraps. On a phone one version follows the other.
 */
export function VersionComparison({ left, right }: { left: ComparedVersion; right: ComparedVersion }) {
	const files = useMemo(() => compareVersions(left.snapshot, right.snapshot), [left.snapshot, right.snapshot]);
	const [expanded, setExpanded] = useState<ReadonlySet<string>>(() => new Set());
	const renamed = !!left.snapshot && !!right.snapshot && left.snapshot.name !== right.snapshot.name;
	const same = !files.length && !renamed && left.snapshot?.isTombstone === right.snapshot?.isTombstone;
	const hasActions = !!left.action || !!right.action;
	const rowCount =
		1 +
		(files.length || renamed ? 0 : 1) +
		(renamed ? 2 : 0) +
		files.reduce((total, file) => {
			const count = file.rows?.length ?? 0;
			const open = expanded.has(file.path) || count <= previewRows;
			return total + 1 + (open ? count : previewRows + 1);
		}, 0) +
		(hasActions ? 1 : 0);
	return (
		<div className={styles.comparison}>
			{([left, right] as const).map((version, index) => {
				const side = index ? "right" : "left";
				return (
					<section
						key={side}
						className={styles.version}
						style={{ "--rows": rowCount } as CSSProperties}
						aria-label={version.title}
					>
						<header>
							<h3>{version.title}</h3>
							{version.detail && <p>{version.detail}</p>}
						</header>
						{!files.length && !renamed && (
							<p className={styles.empty}>
								{same ? "The files are the same." : version.snapshot?.isTombstone ? "Deleted" : "No files"}
							</p>
						)}
						{renamed && (
							<>
								<div className={styles.file}>
									<h4 className={styles.nameLabel}>Skill name</h4>
								</div>
								<div className={styles.line} data-changed="">
									{version.snapshot?.name}
								</div>
							</>
						)}
						{files.map(file => (
							<VersionFile
								key={file.path}
								file={file}
								side={side}
								expanded={expanded.has(file.path)}
								onExpand={() => setExpanded(previous => new Set(previous).add(file.path))}
							/>
						))}
						{hasActions && <div className={styles.action}>{version.action}</div>}
					</section>
				);
			})}
		</div>
	);
}
