// Line-preserving frontmatter model for SKILL.md.
//
// The inline editor never owns the YAML grammar: it keeps every original line
// (comments, blank lines, unknown keys, nested blocks and invalid in-progress
// drafts) verbatim and only rewrites a line when its value is edited through
// the inline rows or the raw view. The Markdown body after the closing
// delimiter is an opaque substring and is never reflowed here.

export interface FrontmatterSplit {
	hasBlock: boolean;
	closed: boolean;
	bom: string;
	openingLine: string;
	blockLines: string[];
	closingLine: string | null;
	/** Raw text after the closing delimiter. Empty when the block is unclosed. */
	body: string;
	lineEnding: "\n" | "\r\n";
}

export type FrontmatterItem =
	| { kind: "field"; key: string; value: string; rawLine: string; edited: boolean }
	| { kind: "group"; key: string; headerLine: string; inserted: boolean; children: FrontmatterChild[] }
	| { kind: "raw"; lines: string[] };

export interface FrontmatterChild {
	key: string;
	value: string;
	rawLine: string;
	edited: boolean;
}

export interface FrontmatterSuggestion {
	key: string;
	label: string;
	detail: string;
	harnessSpecific: boolean;
	/** Lines appended to the block when the suggestion is inserted. */
	insertLines: string[];
}

const KEY_PATTERN = "[A-Za-z0-9_.-]+";
const FIELD_PATTERN = new RegExp(`^(${KEY_PATTERN})\\s*:(.*)$`);
const NESTED_PATTERN = new RegExp(`^([ \\t]+)(${KEY_PATTERN})\\s*:(.*)$`);

function isDelimiter(line: string): boolean {
	const trimmed = line.trim();
	return trimmed === "---" || trimmed === "...";
}

export function splitFrontmatter(text: string): FrontmatterSplit {
	const bom = text.startsWith("﻿") ? "﻿" : "";
	const rest = bom ? text.slice(1) : text;
	const lineEnding: "\n" | "\r\n" = rest.includes("\r\n") ? "\r\n" : "\n";
	const firstBreak = rest.indexOf("\n");
	const firstLine = (firstBreak < 0 ? rest : rest.slice(0, firstBreak)).replace(/\r$/, "");
	if (firstLine.trim() !== "---") {
		return {
			hasBlock: false,
			closed: false,
			bom,
			openingLine: "",
			blockLines: [],
			closingLine: null,
			body: text,
			lineEnding
		};
	}
	const lines = rest.split(/\r?\n/);
	let closingIndex = -1;
	for (let index = 1; index < lines.length; index++) {
		if (isDelimiter(lines[index])) {
			closingIndex = index;
			break;
		}
	}
	if (closingIndex < 0) {
		return {
			hasBlock: true,
			closed: false,
			bom,
			openingLine: lines[0],
			blockLines: lines.slice(1),
			closingLine: null,
			body: "",
			lineEnding
		};
	}
	// Rejoin the body from the split lines so the block can be edited without
	// touching body bytes beyond line-ending normalization on save.
	return {
		hasBlock: true,
		closed: true,
		bom,
		openingLine: lines[0],
		blockLines: lines.slice(1, closingIndex),
		closingLine: lines[closingIndex],
		body: lines.slice(closingIndex + 1).join(lineEnding),
		lineEnding
	};
}

/** Display value for a scalar: unquote single/double-quoted scalars, keep everything else verbatim. */
export function displayScalar(rawValue: string): string {
	const trimmed = rawValue.trim();
	if (trimmed.length >= 2 && trimmed.startsWith('"') && trimmed.endsWith('"')) {
		try {
			const parsed: unknown = JSON.parse(trimmed);
			if (typeof parsed === "string") return parsed;
		} catch {
			// Fall through to the verbatim value.
		}
	}
	if (trimmed.length >= 2 && trimmed.startsWith("'") && trimmed.endsWith("'")) {
		return trimmed.slice(1, -1).replace(/''/g, "'");
	}
	return trimmed;
}

function needsQuoting(value: string): boolean {
	if (value === "") return false;
	if (/^\s|\s$/.test(value)) return true;
	if (/^["'!&*[\]{},#|>@`%?]/.test(value)) return true;
	if (value === "---" || value === "...") return true;
	if (/:\s/.test(value) || value.includes(" #") || value.includes("\t")) return true;
	if (/[\r\n]/.test(value)) return true;
	return false;
}

export function serializeScalar(value: string): string {
	if (value === "") return "";
	return needsQuoting(value) ? JSON.stringify(value) : value;
}

function isNestedScalar(line: string): { indent: string; key: string; rest: string } | null {
	const match = NESTED_PATTERN.exec(line);
	if (!match) return null;
	const [, indent, key, rest] = match;
	if (/^[ \t]*[|>]/.test(rest)) return null;
	return { indent, key, rest: rest.trim() };
}

export function parseFrontmatterItems(blockLines: string[]): FrontmatterItem[] {
	const items: FrontmatterItem[] = [];
	let raw: string[] = [];
	function flushRaw() {
		if (raw.length > 0) {
			items.push({ kind: "raw", lines: raw });
			raw = [];
		}
	}
	let index = 0;
	while (index < blockLines.length) {
		const line = blockLines[index];
		const trimmed = line.trim();
		if (trimmed === "" || trimmed.startsWith("#")) {
			raw.push(line);
			index++;
			continue;
		}
		const field = FIELD_PATTERN.exec(line);
		if (!field) {
			raw.push(line);
			index++;
			continue;
		}
		const [, key, rest] = field;
		const value = rest.trim();
		if (value === "|" || value === ">") {
			// Literal/folded blocks stay verbatim with their indented content.
			const group = [line];
			index++;
			while (index < blockLines.length && /^[ \t]+/.test(blockLines[index]) && blockLines[index].trim() !== "") {
				group.push(blockLines[index]);
				index++;
			}
			flushRaw();
			items.push({ kind: "raw", lines: group });
			continue;
		}
		if (value === "") {
			// Collect the following indented run to decide between an empty
			// scalar, a nested map, or an opaque block.
			const run: string[] = [];
			let cursor = index + 1;
			while (cursor < blockLines.length && /^[ \t]/.test(blockLines[cursor])) {
				run.push(blockLines[cursor]);
				cursor++;
			}
			const meaningful = run.filter(candidate => candidate.trim() !== "" && !candidate.trim().startsWith("#"));
			if (meaningful.length === 0) {
				flushRaw();
				items.push({ kind: "field", key, value: "", rawLine: line, edited: false });
				for (const runLine of run) raw.push(runLine);
				index = cursor;
				continue;
			}
			const nested = meaningful.map(candidate => ({ candidate, parsed: isNestedScalar(candidate) }));
			if (nested.every(entry => entry.parsed)) {
				flushRaw();
				const children: FrontmatterChild[] = nested.map(entry => ({
					key: entry.parsed!.key,
					value: displayScalar(entry.parsed!.rest),
					rawLine: entry.candidate,
					edited: false
				}));
				items.push({ kind: "group", key, headerLine: line, inserted: false, children });
				// Keep interleaved blanks/comments of the run after the group.
				const nestedLines = new Set(meaningful);
				for (const runLine of run) {
					if (!nestedLines.has(runLine)) raw.push(runLine);
				}
				index = cursor;
				continue;
			}
			// Opaque nested content (lists, continuations): keep verbatim.
			flushRaw();
			items.push({ kind: "raw", lines: [line, ...run] });
			index = cursor;
			continue;
		}
		// Plain scalar: a following indented run means a YAML continuation, so
		// keep the whole run verbatim instead of splitting the value.
		const next = blockLines[index + 1];
		if (next !== undefined && /^[ \t]/.test(next) && next.trim() !== "") {
			const group = [line];
			index++;
			while (index < blockLines.length && /^[ \t]/.test(blockLines[index]) && blockLines[index].trim() !== "") {
				group.push(blockLines[index]);
				index++;
			}
			flushRaw();
			items.push({ kind: "raw", lines: group });
			continue;
		}
		flushRaw();
		items.push({ kind: "field", key, value: displayScalar(value), rawLine: line, edited: false });
		index++;
	}
	flushRaw();
	return items;
}

function serializeField(key: string, value: string): string {
	const serialized = serializeScalar(value);
	return serialized === "" ? `${key}:` : `${key}: ${serialized}`;
}

export function serializeFrontmatterItems(items: FrontmatterItem[]): string[] {
	const lines: string[] = [];
	for (const item of items) {
		if (item.kind === "raw") {
			lines.push(...item.lines);
		} else if (item.kind === "field") {
			lines.push(item.edited ? serializeField(item.key, item.value) : item.rawLine);
		} else {
			lines.push(item.inserted ? `${item.key}:` : item.headerLine);
			const indent =
				item.children.length > 0 && !item.children[0].edited ? childIndent(item.children[0].rawLine) : "  ";
			for (const child of item.children) {
				lines.push(child.edited ? `${indent}${serializeField(child.key, child.value)}` : child.rawLine);
			}
		}
	}
	return lines;
}

function childIndent(rawLine: string): string {
	const match = /^[ \t]+/.exec(rawLine);
	return match ? match[0] : "  ";
}

function joinBlock(split: FrontmatterSplit, blockLines: string[], closed: boolean): string {
	const lines = [split.openingLine || "---", ...blockLines];
	if (closed) lines.push(split.closingLine ?? "---");
	return `${split.bom}${lines.join(split.lineEnding)}${split.lineEnding}`;
}

/** Rebuild the full file text after block edits, preserving the body and delimiters. */
export function spliceFrontmatterBlock(split: FrontmatterSplit, blockLines: string[], closed = split.closed): string {
	if (!split.hasBlock) return split.body;
	if (!closed) return joinBlock(split, blockLines, false);
	return `${joinBlock(split, blockLines, true)}${split.body}`;
}

/** Replace only the body, keeping block lines and delimiters identical. */
export function replaceFrontmatterBody(split: FrontmatterSplit, body: string): string {
	if (!split.hasBlock) return body;
	// A body cannot follow an unclosed block, so typing body text closes it.
	const closed = split.closed || body !== "";
	const normalized = split.lineEnding === "\r\n" ? body.replace(/\r?\n/g, "\r\n") : body;
	if (!closed) return joinBlock(split, split.blockLines, false);
	return `${joinBlock(split, split.blockLines, true)}${normalized}`;
}

/** Minimal four-line block for a skill that has no frontmatter yet. */
export function insertFrontmatterTemplate(text: string): string {
	const split = splitFrontmatter(text);
	if (split.hasBlock) return text;
	const body = text.replace(/^\uFEFF/, "");
	const separator = body === "" ? "" : split.lineEnding;
	return `---${split.lineEnding}name:${split.lineEnding}description:${split.lineEnding}---${split.lineEnding}${separator}${body}`;
}

export const FRONTMATTER_SUGGESTIONS: FrontmatterSuggestion[] = [
	{
		key: "name",
		label: "name",
		detail: "Skill name shown across the dashboard",
		harnessSpecific: false,
		insertLines: ["name:"]
	},
	{
		key: "description",
		label: "description",
		detail: "What the skill does",
		harnessSpecific: false,
		insertLines: ["description:"]
	},
	{
		key: "license",
		label: "license",
		detail: "Distribution license, for example MIT",
		harnessSpecific: false,
		insertLines: ["license:"]
	},
	{
		key: "compatibility",
		label: "compatibility",
		detail: "Environments the skill supports",
		harnessSpecific: true,
		insertLines: ["compatibility:"]
	},
	{
		key: "allowed-tools",
		label: "allowed-tools",
		detail: "Tools the skill may use",
		harnessSpecific: true,
		insertLines: ["allowed-tools:"]
	},
	{
		key: "metadata",
		label: "metadata",
		detail: "Nested map, for example author and version",
		harnessSpecific: false,
		insertLines: ["metadata:", "  author:"]
	}
];

export function isValidFrontmatterKey(key: string): boolean {
	return new RegExp(`^${KEY_PATTERN}$`).test(key);
}
