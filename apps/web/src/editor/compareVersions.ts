import { Text } from "@codemirror/state";
import { Chunk } from "@codemirror/merge";
import type { LibraryFileInput, LibrarySnapshot } from "../api/library";
import { decodeText, fileBytes } from "./files";

type Segment = { text: string; changed: boolean };
export type ComparedLine = { segments: Segment[]; changed: boolean };
type ComparedPair = { left?: ComparedLine; right?: ComparedLine };
/** One line of both versions side by side, or a run of lines both share. A missing side has no such line. */
export type ComparedRow = ComparedPair | { unchanged: number };
export type ComparedFile = {
	path: string;
	left?: LibraryFileInput;
	right?: LibraryFileInput;
	/** Missing when either version is not text. */
	rows?: ComparedRow[];
	changedLines: number;
	executableChanged: boolean;
};

// Lines of shared text kept around each change, so it can be placed in the file.
const context = 2;

const toText = (value: string) => Text.of(value.split(/\r\n?|\n/));
const plain = (text: string): ComparedLine => ({ segments: [{ text, changed: false }], changed: false });

/** The lines a chunk covers in one version, with the characters that differ marked. */
function chunkLines(doc: Text, from: number, to: number, ranges: { from: number; to: number }[]): ComparedLine[] {
	if (from === to) return [];
	const lines: ComparedLine[] = [];
	const last = doc.lineAt(Math.min(to - 1, doc.length)).number;
	for (let number = doc.lineAt(from).number; number <= last; number++) {
		const line = doc.line(number);
		const segments: Segment[] = [];
		let position = line.from;
		for (const range of ranges) {
			const start = Math.max(range.from, position);
			const end = Math.min(range.to, line.to);
			if (start >= end) continue;
			if (start > position) segments.push({ text: doc.sliceString(position, start), changed: false });
			segments.push({ text: doc.sliceString(start, end), changed: true });
			position = end;
		}
		if (position < line.to || !segments.length)
			segments.push({ text: doc.sliceString(position, line.to), changed: false });
		lines.push({ segments, changed: true });
	}
	return lines;
}

const lineText = (line: ComparedLine) => line.segments.map(segment => segment.text).join("");

/** Chunks can include equal lines, and a line with no counterpart differs as a whole rather than word by word. */
function pairLines(left: ComparedLine | undefined, right: ComparedLine | undefined): ComparedPair {
	if (left && right) {
		const text = lineText(left);
		return text === lineText(right) ? { left: plain(text), right: plain(text) } : { left, right };
	}
	const line = { ...plain(lineText((left ?? right)!)), changed: true };
	return left ? { left: line } : { right: line };
}

function compareText(left: string, right: string): { rows: ComparedRow[]; changedLines: number } {
	const a = toText(left);
	const b = toText(right);
	const rows: ComparedRow[] = [];
	let changedLines = 0;
	let next = 1;
	const shared = (end: number, afterChange: boolean, beforeChange: boolean) => {
		const head = afterChange ? context : 0;
		const tail = beforeChange ? context : 0;
		const hidden = end - next - head - tail;
		for (let number = next; number < end; number++) {
			// A single hidden line takes as much room as the note that replaces it.
			if (hidden > 1 && number === next + head) {
				rows.push({ unchanged: hidden });
				number += hidden - 1;
				continue;
			}
			const line = plain(a.line(number).text);
			rows.push({ left: line, right: line });
		}
		next = end;
	};
	const chunks = Chunk.build(a, b, { scanLimit: 500, timeout: 250 });
	chunks.forEach((chunk, index) => {
		shared(chunk.fromA > a.length ? a.lines + 1 : a.lineAt(chunk.fromA).number, index > 0, true);
		const { changes } = chunk;
		const lefts = chunkLines(
			a,
			chunk.fromA,
			chunk.toA,
			changes.map(change => ({ from: chunk.fromA + change.fromA, to: chunk.fromA + change.toA }))
		);
		const rights = chunkLines(
			b,
			chunk.fromB,
			chunk.toB,
			changes.map(change => ({ from: chunk.fromB + change.fromB, to: chunk.fromB + change.toB }))
		);
		const length = Math.max(lefts.length, rights.length);
		for (let line = 0; line < length; line++) {
			const row = pairLines(lefts[line], rights[line]);
			rows.push(row);
			if (row.left?.changed || row.right?.changed) changedLines++;
		}
		next += lefts.length;
	});
	if (chunks.length) shared(a.lines + 1, true, false);
	return { rows, changedLines };
}

/** The files that differ between two versions of a skill, in path order. */
export function compareVersions(left: LibrarySnapshot | null, right: LibrarySnapshot | null): ComparedFile[] {
	const lefts = new Map(left?.files.map(file => [file.relativePath, file]));
	const rights = new Map(right?.files.map(file => [file.relativePath, file]));
	return [...new Set([...lefts.keys(), ...rights.keys()])].sort().flatMap(path => {
		const before = lefts.get(path);
		const after = rights.get(path);
		const executableChanged = !!before && !!after && before.isExecutable !== after.isExecutable;
		if (before?.contentBase64 === after?.contentBase64 && !executableChanged) return [];
		const file = { path, left: before, right: after, executableChanged, changedLines: 0 };
		const texts = [before, after].map(item => (item ? decodeText(item) : ""));
		if (texts[0] === null || texts[1] === null) return [file];
		if (before && after) return [{ ...file, ...compareText(texts[0], texts[1]) }];
		// An added or removed file has no counterpart to line up with.
		const lines = toText(texts[0] || texts[1]).toJSON();
		if (lines.length > 1 && lines.at(-1) === "") lines.pop();
		return [
			{
				...file,
				changedLines: lines.length,
				rows: lines.map(text => (before ? pairLines(plain(text), undefined) : pairLines(undefined, plain(text))))
			}
		];
	});
}

export function fileSize(file: LibraryFileInput): string {
	const bytes = fileBytes(file).length;
	return bytes < 1024 ? `${bytes} bytes` : `${(bytes / 1024).toFixed(1)} KB`;
}
