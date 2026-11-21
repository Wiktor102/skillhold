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
export const FIELD_PATTERN = new RegExp(`^(${KEY_PATTERN})\\s*:(.*)$`);
export const NESTED_PATTERN = new RegExp(`^([ \\t]+)(${KEY_PATTERN})\\s*:(.*)$`);

export function isFrontmatterDelimiter(line: string): boolean {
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
		if (isFrontmatterDelimiter(lines[index])) {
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
