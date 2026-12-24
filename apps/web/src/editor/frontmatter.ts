// Line-oriented frontmatter support for SKILL.md.
//
// The inline editor never rewrites YAML: the document stays plain text and all
// structural edits are ordinary text insertions, so comments, blank lines,
// unknown keys, nested blocks, invalid in-progress drafts and the body survive
// every edit. This module only locates the block, suggests known keys and
// validates key spellings.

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

export interface FrontmatterSuggestion {
	key: string;
	label: string;
	detail: string;
	harnessSpecific: boolean;
}

export const KEY_PATTERN = "[A-Za-z0-9_.-]+";
export const QUOTED_KEY_PATTERN = `"(?:[^"\\\\]|\\\\.)*"|'(?:[^']|'')*'`;
export const FIELD_PATTERN = new RegExp(`^(${KEY_PATTERN})\\s*:(.*)$`);
export const NESTED_PATTERN = new RegExp(`^([ \\t]+)(${KEY_PATTERN})\\s*:(.*)$`);

const BLOCK_SCALAR_PATTERN = "[|>](?:[+-]?[1-9]?|[1-9][+-]?)?\\s*(?:#.*)?$";

export function isFrontmatterDelimiter(line: string): boolean {
	const trimmed = line.trim();
	return trimmed === "---" || trimmed === "...";
}

/**
 * Index of the closing delimiter line, or -1 when the block is unclosed.
 *
 * A `---`/`...` line only closes the block when it is not scalar content: a
 * literal or folded block scalar (`|`, `>`, with optional chomping and indent
 * indicators) swallows deeper-indented lines, including inner `---` lines,
 * until indentation returns to the header level. Blank lines never end the
 * scalar. This is a conservative heuristic for drafts, not a YAML parser:
 * quoted multiline scalars are not tracked.
 */
export function findFrontmatterClose(lines: string[]): number {
	if (lines.length === 0 || lines[0].trim() !== "---") return -1;
	const BLOCK_HEADER_PATTERN = new RegExp(
		`^([ \\t]*)(?:${KEY_PATTERN}|${QUOTED_KEY_PATTERN})\\s*:\\s*${BLOCK_SCALAR_PATTERN}`
	);
	let scalarIndent: number | null = null;
	for (let index = 1; index < lines.length; index++) {
		const line = lines[index];
		if (scalarIndent !== null) {
			const indent = scalarIndentOf(line);
			// Blank lines are scalar content and never close the block.
			if (indent === null || indent > scalarIndent) continue;
			scalarIndent = null;
		}
		if (line.trim() === "" || line.trim().startsWith("#")) continue;
		if (isFrontmatterDelimiter(line)) return index;
		const header = BLOCK_HEADER_PATTERN.exec(line);
		if (header) scalarIndent = scalarIndentOf(header[1] + "x");
	}
	return -1;
}

/**
 * Leading-whitespace width, or null for blank lines. Tabs sort deeper than
 * spaces so tab-indented drafts stay conservative (kept as content).
 */
function scalarIndentOf(line: string): number | null {
	let indent = 0;
	let index = 0;
	for (; index < line.length; index++) {
		const character = line[index];
		if (character === " ") indent++;
		else if (character === "\t") indent += 8;
		else break;
	}
	return index === line.length ? null : indent;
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
	const closingIndex = findFrontmatterClose(lines);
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

export const FRONTMATTER_SUGGESTIONS: FrontmatterSuggestion[] = [
	{
		key: "name",
		label: "name",
		detail: "Skill name shown across the dashboard",
		harnessSpecific: false
	},
	{
		key: "description",
		label: "description",
		detail: "What the skill does",
		harnessSpecific: false
	},
	{
		key: "license",
		label: "license",
		detail: "Distribution license, for example MIT",
		harnessSpecific: false
	},
	{
		key: "compatibility",
		label: "compatibility",
		detail: "Environments the skill supports",
		harnessSpecific: true
	},
	{
		key: "allowed-tools",
		label: "allowed-tools",
		detail: "Tools the skill may use",
		harnessSpecific: true
	},
	{
		key: "metadata",
		label: "metadata",
		detail: "Nested map, for example author and version",
		harnessSpecific: false
	}
];

export const NESTED_METADATA_SUGGESTIONS: FrontmatterSuggestion[] = [
	{
		key: "author",
		label: "author",
		detail: "Nested under metadata",
		harnessSpecific: false
	},
	{
		key: "version",
		label: "version",
		detail: "Nested under metadata",
		harnessSpecific: false
	}
];

export function isValidFrontmatterKey(key: string): boolean {
	return new RegExp(`^${KEY_PATTERN}$`).test(key);
}

/**
 * Soft validation for the skill `name` value against the Agent Skills
 * identity rules: lowercase letters, digits and hyphens, 1-64 characters,
 * no leading/trailing hyphen, no consecutive hyphens. Returns a message or
 * null when the value is fine. Empty values are incomplete drafts rather
 * than violations, so they pass. The parent-directory match is deliberately
 * out of scope here: the editor owns file content, not the directory the
 * skill was discovered in.
 */
export function validateSkillName(rawValue: string): string | null {
	let name = rawValue.trim();
	if (name.length >= 2 && name.startsWith('"') && name.endsWith('"')) {
		try {
			const parsed: unknown = JSON.parse(name);
			if (typeof parsed !== "string") return "Skill name must be a quoted string.";
			name = parsed;
		} catch {
			return "Skill name must use valid quoting.";
		}
	} else if (name.length >= 2 && name.startsWith("'") && name.endsWith("'")) {
		name = name.slice(1, -1).replace(/''/g, "'");
	}
	if (name.length === 0) return null;
	if (name.length > 64) return "Skill name must be 64 characters or fewer.";
	if (!/^[a-z0-9-]+$/.test(name)) return "Skill name must use lowercase letters, digits and hyphens only.";
	if (name.startsWith("-") || name.endsWith("-")) return "Skill name must not start or end with a hyphen.";
	if (name.includes("--")) return "Skill name must not contain consecutive hyphens.";
	return null;
}

/**
 * The `description` from SKILL.md front matter as one line, for showing under
 * the skill name. The Library's comes from FrontmatterMetadataExtractor, so
 * both must read multi-line values the same way.
 */
export function frontmatterDescription(text: string): string | undefined {
	const { closed, blockLines } = splitFrontmatter(text);
	if (!closed) return undefined;
	const start = blockLines.findIndex(line => FIELD_PATTERN.exec(line)?.[1] === "description");
	if (start < 0) return undefined;
	const first = FIELD_PATTERN.exec(blockLines[start])![2].trim();
	const isBlock = new RegExp(`^${BLOCK_SCALAR_PATTERN}`).test(first);
	const parts = isBlock || !first ? [] : [first];
	for (const line of blockLines.slice(start + 1)) {
		const part = line.trim();
		if (!part) continue;
		if (!/^[ \t]/.test(line)) break;
		if (isBlock || !part.startsWith("#") || /^["']/.test(parts[0] ?? "")) parts.push(part);
	}
	const value = parts.join(" ");
	if (isBlock) return value || undefined;
	// Tags, anchors and collections are not text.
	if (/^[!&*[{|>]/.test(value) || (!first && /^-(\s|$)|^[^"'].*:(\s|$)/.test(parts[0] ?? ""))) return undefined;
	if (/^".*"$/.test(value)) {
		try {
			return String(JSON.parse(value)) || undefined;
		} catch {
			return undefined;
		}
	}
	if (/^'.*'$/.test(value)) return value.slice(1, -1).replaceAll("''", "'") || undefined;
	return value || undefined;
}
