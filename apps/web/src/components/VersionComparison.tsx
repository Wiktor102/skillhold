import { Fragment, useMemo, useState, type CSSProperties, type ReactNode } from "react";
import type { LibraryFileInput, LibrarySnapshot } from "../api/library";
import {
	compareVersions,
	fileSize,
	type ComparedFile,
	type ComparedLine,
	type ComparedRow
} from "../editor/compareVersions";
import { useComparisonView } from "../hooks/useComparisonView";
import styles from "./VersionComparison.module.css";

// Longer comparisons open on request, so the choice under them stays within reach.
const previewRows = 40;

export type ComparedVersion = {
	/** A word or two that labels this version's lines. */
	name: string;
	detail?: string;
	/** What to say about a file that only this version has. */
	only: string;
	tone: "shared" | "other" | "before";
	/** Null when there is no such version, for example before a skill's first one. */
	snapshot: LibrarySnapshot | null;
};

type Sides<T> = { left: T; right: T };
const sides = ["left", "right"] as const;

/** Switches every comparison between one list and two columns. Phones only have room for the list. */
export function ComparisonViewToggle() {
	const [view, setView] = useComparisonView();
	return (
		<div className={styles.toggle} role="group" aria-label="Comparison layout">
			<button type="button" aria-pressed={view === "inline"} onClick={() => setView("inline")}>
				Inline
			</button>
			<button type="button" aria-pressed={view === "split"} onClick={() => setView("split")}>
				Side by side
			</button>
		</div>
	);
}

function Line({ line }: { line: ComparedLine }) {
	return (
		<div className={styles.line}>
			{line.segments.map((segment, index) =>
				segment.changed ? <mark key={index}>{segment.text}</mark> : <Fragment key={index}>{segment.text}</Fragment>
			)}
		</div>
	);
}

/** One difference. Each version's part is labelled and tinted, and left out when that version has nothing here. */
function Difference({ versions, content }: { versions: Sides<ComparedVersion>; content: Sides<ReactNode[]> }) {
	const rows = Math.max(content.left.length, content.right.length);
	return (
		<div className={styles.difference}>
			{sides.map(
				side =>
					content[side].length > 0 && (
						<div
							key={side}
							role="group"
							aria-label={versions[side].name}
							className={styles.part}
							data-side={side}
							data-tone={versions[side].tone}
							style={{ "--rows": rows } as CSSProperties}
						>
							<span className={styles.label} aria-hidden="true">
								{versions[side].name}
							</span>
							<div className={styles.lines}>{content[side]}</div>
						</div>
					)
			)}
		</div>
	);
}

type Block = { unchanged: number } | { context: ComparedLine[] } | { lines: Sides<ComparedLine[]> };

/** Joins neighbouring rows, so each run of changed lines reads as one difference. */
function toBlocks(rows: ComparedRow[]): Block[] {
	const blocks: Block[] = [];
	for (const row of rows) {
		const last = blocks.at(-1);
		if ("unchanged" in row) blocks.push(row);
		else if (row.left?.changed || row.right?.changed) {
			const block = last && "lines" in last ? last : { lines: { left: [], right: [] } };
			if (block !== last) blocks.push(block);
			for (const side of sides) if (row[side]) block.lines[side].push(row[side]);
		} else if (row.left?.segments.some(segment => segment.text.trim())) {
			if (last && "context" in last) last.context.push(row.left);
			else blocks.push({ context: [row.left] });
		}
	}
	return blocks;
}

function fileNote(file: ComparedFile, versions: Sides<ComparedVersion>) {
	const side = !file.left ? "right" : !file.right ? "left" : null;
	const other = side === "left" ? "right" : "left";
	// Next to a deleted version, or none at all, every file would say the same.
	if (side) return versions[other].snapshot && !versions[other].snapshot.isTombstone ? versions[side].only : null;
	return file.rows && !file.changedLines && file.left?.contentBase64 !== file.right?.contentBase64
		? "only line endings differ"
		: null;
}

function BinaryFile({ file }: { file: LibraryFileInput }) {
	return (
		<div className={styles.fact}>
			Binary file, {fileSize(file)}{" "}
			<a
				download={file.relativePath.split("/").at(-1)}
				href={`data:application/octet-stream;base64,${file.contentBase64}`}
			>
				Download
			</a>
		</div>
	);
}

function ComparedFileSection({ file, versions }: { file: ComparedFile; versions: Sides<ComparedVersion> }) {
	const [expanded, setExpanded] = useState(false);
	const rows = file.rows ?? [];
	const hidden = expanded ? 0 : Math.max(rows.length - previewRows, 0);
	const note = fileNote(file, versions);
	const facts = (describe: (version: LibraryFileInput) => ReactNode) => ({
		left: file.left ? [<Fragment key="fact">{describe(file.left)}</Fragment>] : [],
		right: file.right ? [<Fragment key="fact">{describe(file.right)}</Fragment>] : []
	});
	return (
		<section className={styles.file} aria-label={file.path}>
			<h3>
				{file.path}
				{note && <span>{note}</span>}
			</h3>
			{file.executableChanged && (
				<Difference
					versions={versions}
					content={facts(version => (
						<div className={styles.fact}>{version.isExecutable ? "Executable" : "Not executable"}</div>
					))}
				/>
			)}
			{!file.rows && file.left?.contentBase64 !== file.right?.contentBase64 && (
				<Difference
					versions={versions}
					content={facts(version => (
						<BinaryFile file={version} />
					))}
				/>
			)}
			{toBlocks(rows.slice(0, rows.length - hidden)).map((block, index) =>
				"unchanged" in block ? (
					<div key={index} className={styles.gap}>
						<span aria-hidden="true">⋯</span>
						<span className="visually-hidden">{block.unchanged} unchanged lines</span>
					</div>
				) : "context" in block ? (
					<div key={index} className={styles.context}>
						{block.context.map((line, number) => (
							<Line key={number} line={line} />
						))}
					</div>
				) : (
					<Difference
						key={index}
						versions={versions}
						content={{
							left: block.lines.left.map((line, number) => <Line key={number} line={line} />),
							right: block.lines.right.map((line, number) => <Line key={number} line={line} />)
						}}
					/>
				)
			)}
			{hidden > 0 && (
				<button type="button" className={styles.more} onClick={() => setExpanded(true)}>
					Show {hidden} more {hidden === 1 ? "line" : "lines"}
				</button>
			)}
		</section>
	);
}

/** What differs between two versions of a skill, as one list or in two columns. */
export function VersionComparison({ left, right }: Sides<ComparedVersion>) {
	const [view] = useComparisonView();
	const files = useMemo(() => compareVersions(left.snapshot, right.snapshot), [left.snapshot, right.snapshot]);
	const versions = { left, right };
	const renamed = !!left.snapshot && !!right.snapshot && left.snapshot.name !== right.snapshot.name;
	const nameLine = (name: string | undefined) => [
		<Line key="name" line={{ segments: [{ text: name ?? "", changed: false }], changed: true }} />
	];
	return (
		<div className={styles.comparison} data-view={view}>
			<div className={styles.versions}>
				{sides.map(
					side =>
						versions[side].snapshot && (
							<p key={side} data-side={side} data-tone={versions[side].tone}>
								<strong>{versions[side].name}</strong> {versions[side].detail}
							</p>
						)
				)}
			</div>
			{renamed && (
				<section className={styles.file} aria-label="Skill name">
					<h3>Skill name</h3>
					<Difference
						versions={versions}
						content={{ left: nameLine(left.snapshot?.name), right: nameLine(right.snapshot?.name) }}
					/>
				</section>
			)}
			{files.map(file => (
				<ComparedFileSection key={file.path} file={file} versions={versions} />
			))}
			{!files.length && !renamed && (
				<p className={styles.empty}>
					{left.snapshot?.isTombstone === right.snapshot?.isTombstone
						? "The files are the same."
						: "The other version has no files."}
				</p>
			)}
		</div>
	);
}
