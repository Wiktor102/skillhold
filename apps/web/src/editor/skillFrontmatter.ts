// Inline frontmatter affordances for SKILL.md, rendered inside the existing
// Markdown editor. The document stays plain text: decorations only tint keys
// and delimiters, Tab walks value starts, and completion inserts `key: `
// lines. Nothing is rewritten, so comments, order, unknown keys, nested
// blocks, invalid drafts and the body survive every edit. All position logic
// below is pure over `\n`-separated document text, which is how CodeMirror
// hands the buffer to extensions.

import { autocompletion, startCompletion, type CompletionContext, type CompletionResult } from "@codemirror/autocomplete";
import type { markdown } from "@codemirror/lang-markdown";
import { EditorState, Prec, RangeSetBuilder, type Extension, type TransactionSpec } from "@codemirror/state";
import {
	Decoration,
	EditorView,
	ViewPlugin,
	WidgetType,
	keymap,
	type DecorationSet,
	type ViewUpdate
} from "@codemirror/view";
import {
	FIELD_PATTERN,
	FRONTMATTER_SUGGESTIONS,
	NESTED_METADATA_SUGGESTIONS,
	NESTED_PATTERN,
	findFrontmatterClose,
	isFrontmatterDelimiter,
	splitFrontmatter,
	validateSkillName
} from "./frontmatter";

type MarkdownExtension = NonNullable<NonNullable<Parameters<typeof markdown>[0]>["extensions"]>;

/**
 * Reads the frontmatter as one plain block. Markdown alone takes the fields
 * plus the closing `---` for a heading, which styles and folds them as one.
 */
export const frontmatterSyntax: MarkdownExtension = {
	defineNodes: [{ name: "Frontmatter", block: true }],
	parseBlock: [
		{
			name: "Frontmatter",
			before: "IndentedCode",
			parse(cx, line) {
				if (cx.lineStart !== 0 || line.text.trim() !== "---") return false;
				const lines = [line.text];
				let closed = false;
				while (!closed && cx.nextLine()) {
					lines.push(line.text);
					closed = isFrontmatterDelimiter(line.text) && findFrontmatterClose(lines) === lines.length - 1;
				}
				if (closed) cx.nextLine();
				cx.addElement(cx.elt("Frontmatter", 0, cx.prevLineEnd()));
				return true;
			}
		}
	]
};

export interface FrontmatterSpan {
	from: number;
	to: number;
	/** Field key for value spans, so the skill name can warn softly. */
	key?: string;
	/** Whether the value sits at the block top level (not nested). */
	topLevel?: boolean;
}

export interface FrontmatterMap {
	hasBlock: boolean;
	closed: boolean;
	/** Key spans for the subtle tint. */
	keys: FrontmatterSpan[];
	/** Whole delimiter lines. */
	delims: FrontmatterSpan[];
	/** Value spans hugging the scalar text. */
	values: FrontmatterSpan[];
	/** Caret stops at the start of each scalar value. */
	valueStarts: number[];
	/** Start offset of the closing delimiter line, or null when unclosed. */
	closingFrom: number | null;
	/** End offset of the closing delimiter line, or null when unclosed. */
	closingTo: number | null;
	/** First body offset, or null when there is no body. */
	bodyStart: number | null;
}

const EMPTY_MAP: FrontmatterMap = {
	hasBlock: false,
	closed: false,
	keys: [],
	delims: [],
	values: [],
	valueStarts: [],
	closingFrom: null,
	closingTo: null,
	bodyStart: null
};

function valueSpanOnLine(line: string, lineStart: number): FrontmatterSpan | null {
	const field = FIELD_PATTERN.exec(line);
	const nested = field ? null : NESTED_PATTERN.exec(line);
	const match = field ?? nested;
	if (!match) return null;
	const key = field ? field[1] : nested![2];
	const rest = match[match.length - 1];
	// Literal and folded markers own the following lines; leave them alone.
	if (/^\s*[|>]\s*(#.*)?$/.test(rest)) return null;
	const colon = line.indexOf(":");
	let from = lineStart + colon + 1;
	while (from < lineStart + line.length && (line[from - lineStart] === " " || line[from - lineStart] === "\t")) {
		from++;
	}
	let to = lineStart + line.length;
	while (to > from && (line[to - lineStart - 1] === " " || line[to - lineStart - 1] === "\t")) {
		to--;
	}
	return { from, to, key, topLevel: field !== null };
}

function keySpanOnLine(line: string, lineStart: number): (FrontmatterSpan & { key: string }) | null {
	const field = FIELD_PATTERN.exec(line);
	if (field) return { from: lineStart, to: lineStart + field[1].length, key: field[1] };
	const nested = NESTED_PATTERN.exec(line);
	if (nested) {
		return {
			from: lineStart + nested[1].length,
			to: lineStart + nested[1].length + nested[2].length,
			key: nested[2]
		};
	}
	return null;
}

/** Locate keys, delimiters, Tab stops and the body entry of a document. */
export function mapFrontmatter(text: string): FrontmatterMap {
	const lines = text.split("\n");
	const closingIndex = findFrontmatterClose(lines);
	if (closingIndex < 0 && (lines.length === 0 || lines[0].trim() !== "---")) return EMPTY_MAP;
	const closed = closingIndex >= 0;
	const blockEnd = closed ? closingIndex : lines.length;
	const keys: FrontmatterSpan[] = [];
	const delims: FrontmatterSpan[] = [];
	const values: FrontmatterSpan[] = [];
	let offset = 0;
	for (let index = 0; index < lines.length; index++) {
		const line = lines[index];
		const lineStart = offset;
		if (index === 0 || (closed && index === closingIndex)) {
			delims.push({ from: lineStart, to: lineStart + line.length });
		} else if (index < blockEnd) {
			const key = keySpanOnLine(line, lineStart);
			if (key) keys.push(key);
			const value = valueSpanOnLine(line, lineStart);
			if (value !== null) values.push(value);
		}
		offset += line.length + 1;
	}
	const valueStarts = values.map(value => value.from);
	let closingFrom: number | null = null;
	let closingTo: number | null = null;
	let bodyStart: number | null = null;
	if (closed) {
		closingFrom = delims[1].from;
		closingTo = delims[1].to;
		bodyStart = closingTo + 1;
		if (bodyStart > text.length) bodyStart = text.length;
	}
	return { hasBlock: true, closed, keys, delims, values, valueStarts, closingFrom, closingTo, bodyStart };
}

export type FrontmatterTabTarget = { kind: "caret"; pos: number } | { kind: "add" };

/**
 * Next Tab stop: value starts, then the `+ field` affordance, then the body.
 * Plain caret positions keep their document behavior.
 */
export function nextTabTarget(text: string, pos: number): FrontmatterTabTarget | null {
	const map = mapFrontmatter(text);
	if (!map.hasBlock) return null;
	for (const stop of map.valueStarts) {
		if (stop > pos) return { kind: "caret", pos: stop };
	}
	if (map.closed && map.closingTo !== null && map.bodyStart !== null) {
		if (pos < map.closingTo) return { kind: "add" };
		if (pos < map.bodyStart) return { kind: "caret", pos: map.bodyStart };
	}
	return null;
}

/** Previous Tab stop, mirroring the forward walk back out of the body. */
export function prevTabTarget(text: string, pos: number): FrontmatterTabTarget | null {
	const map = mapFrontmatter(text);
	if (!map.hasBlock) return null;
	if (map.closed && map.bodyStart !== null && pos >= map.bodyStart) return { kind: "add" };
	let target: number | null = null;
	for (const stop of map.valueStarts) {
		if (stop < pos) target = stop;
		else break;
	}
	if (target !== null) return { kind: "caret", pos: target };
	return null;
}

/**
 * Build a Tab/Shift-Tab move: a selection transaction, `"add"` to focus the
 * `+ field` affordance, or null when the editor should handle the key.
 */
export function navigateFrontmatter(state: EditorState, direction: 1 | -1): TransactionSpec | "add" | null {
	const target =
		direction === 1
			? nextTabTarget(state.doc.toString(), state.selection.main.head)
			: prevTabTarget(state.doc.toString(), state.selection.main.head);
	if (!target) return null;
	if (target.kind === "add") return "add";
	return { selection: { anchor: target.pos }, scrollIntoView: true };
}

export interface FieldCompletionTarget {
	from: number;
	prefix: string;
	inGroup: boolean;
}

/**
 * Decide whether the cursor is typing a key on a frontmatter line, and under
 * which group when indented. Pure over document text, line number (1-based)
 * and the cursor column.
 */
export function fieldCompletionTarget(text: string, lineNumber: number, column: number): FieldCompletionTarget | null {
	const lines = text.split("\n");
	if (lines.length === 0 || lines[0].trim() !== "---") return null;
	const closingIndex = findFrontmatterClose(lines);
	const blockEnd = closingIndex >= 0 ? closingIndex : lines.length;
	const row = lineNumber - 1;
	if (row < 1 || row >= blockEnd) return null;
	const line = lines[row];
	const before = line.slice(0, column);
	const after = line.slice(column);
	const word = /^([ \t]*)([A-Za-z0-9_.-]*)$/.exec(before);
	if (!word || !/^[A-Za-z0-9_.-]*$/.test(after)) return null;
	const [, indent, prefix] = word;
	let lineStart = 0;
	for (let index = 0; index < row; index++) lineStart += lines[index].length + 1;
	const from = lineStart + indent.length;
	// A nested context needs an empty-valued header with a smaller indent
	// above the cursor.
	let inGroup = false;
	if (indent.length > 0) {
		for (let above = row - 1; above >= 1; above--) {
			const candidate = lines[above];
			if (candidate.trim() === "" || candidate.trim().startsWith("#")) continue;
			const header = /^([ \t]*)([A-Za-z0-9_.-]+)\s*:(.*)$/.exec(candidate);
			if (header && header[3].trim() === "" && header[1].length < indent.length) inGroup = true;
			break;
		}
	}
	return { from, prefix, inGroup };
}

export interface FieldCompletionOption {
	label: string;
	detail: string;
	apply: string;
}

/** Completion entries for a key prefix, honouring the nested context. */
export function buildFieldOptions(prefix: string, inGroup: boolean): FieldCompletionOption[] {
	const pool = inGroup ? NESTED_METADATA_SUGGESTIONS : FRONTMATTER_SUGGESTIONS;
	return pool
		.filter(entry => entry.key.startsWith(prefix))
		.map(entry => ({
			label: entry.key,
			detail: entry.harnessSpecific ? `${entry.detail} · harness-specific` : entry.detail,
			apply: entry.key === "metadata" && !inGroup ? "metadata:\n  " : `${entry.key}: `
		}));
}

function frontmatterCompletionSource(context: CompletionContext): CompletionResult | null {
	const line = context.state.doc.lineAt(context.pos);
	const target = fieldCompletionTarget(context.state.doc.toString(), line.number, context.pos - line.from);
	if (!target) return null;
	const options = buildFieldOptions(target.prefix, target.inGroup);
	if (options.length === 0) return null;
	return { from: target.from, validFor: /^[A-Za-z0-9_.-]*$/, options };
}

/** Pure insertion for the `+` affordance: a blank line above the closing delimiter. */
export function addFieldEdit(text: string): { from: number; insert: string } | null {
	const map = mapFrontmatter(text);
	if (!map.hasBlock || !map.closed || map.closingFrom === null) return null;
	return { from: map.closingFrom, insert: "\n" };
}

class AddFieldWidget extends WidgetType {
	toDOM(view: EditorView): HTMLElement {
		const button = document.createElement("button");
		button.className = "skfm-add";
		button.type = "button";
		button.textContent = "+ field";
		button.title = "Add field";
		button.setAttribute("aria-label", "Add frontmatter field");
		button.addEventListener("mousedown", event => {
			event.preventDefault();
			event.stopPropagation();
		});
		button.addEventListener("click", () => insertFieldLine(view));
		button.addEventListener("keydown", event => {
			if (event.key !== "Tab") return;
			event.preventDefault();
			const map = mapFrontmatter(view.state.doc.toString());
			if (event.shiftKey) {
				const last = map.valueStarts[map.valueStarts.length - 1];
				if (last !== undefined) view.dispatch({ selection: { anchor: last }, scrollIntoView: true });
			} else if (map.bodyStart !== null) {
				view.dispatch({ selection: { anchor: map.bodyStart }, scrollIntoView: true });
			}
			view.focus();
		});
		return button;
	}
	eq(): boolean {
		return true;
	}
}

function insertFieldLine(view: EditorView) {
	const edit = addFieldEdit(view.state.doc.toString());
	if (!edit) return;
	view.dispatch({ changes: { from: edit.from, insert: edit.insert }, selection: { anchor: edit.from } });
	view.focus();
	startCompletion(view);
}

function focusAddButton(view: EditorView): boolean {
	const button = view.dom.querySelector(".skfm-add");
	if (button instanceof HTMLElement) {
		button.focus();
		return true;
	}
	return false;
}

export type FrontmatterDecorationKind = "key" | "delim" | "val" | "val-active" | "name-warn" | "add" | "managed";

export interface FrontmatterDecorationSpan {
	from: number;
	to: number;
	kind: FrontmatterDecorationKind;
	title?: string;
}

export interface DecorationOptions {
	readOnly: boolean;
	/** Cursor offset for the active-value cue, or null when unfocused. */
	cursor: number | null;
}

/** Decoration spans in the ascending order RangeSetBuilder requires. */
export function decorationSpans(text: string, options: DecorationOptions): FrontmatterDecorationSpan[] {
	const map = mapFrontmatter(text);
	if (!map.hasBlock) return [];
	const lines = text.split("\n");
	let closingLine = lines.length;
	if (map.closed && map.closingFrom !== null) {
		let offset = 0;
		for (let index = 0; index < lines.length; index++) {
			if (offset === map.closingFrom) {
				closingLine = index + 1;
				break;
			}
			offset += lines[index].length + 1;
		}
	}
	const spans: FrontmatterDecorationSpan[] = [];
	for (const span of map.keys) spans.push({ from: span.from, to: span.to, kind: "key" });
	for (const span of map.delims) spans.push({ from: span.from, to: span.to, kind: "delim" });
	for (const span of map.values) {
		if (span.from === span.to) continue;
		if (span.topLevel && span.key?.toLowerCase() === "name") {
			const warning = validateSkillName(text.slice(span.from, span.to));
			if (warning) {
				spans.push({ from: span.from, to: span.to, kind: "name-warn", title: warning });
				continue;
			}
		}
		const active = options.cursor !== null && span.from <= options.cursor && options.cursor <= span.to;
		spans.push({ from: span.from, to: span.to, kind: active ? "val-active" : "val" });
	}
	let lineStart = 0;
	for (let line = 1; line <= closingLine; line++) {
		spans.push({ from: lineStart, to: lineStart, kind: "managed" });
		if (line - 1 < lines.length) lineStart += lines[line - 1].length + 1;
	}
	if (!options.readOnly && map.closingTo !== null) {
		spans.push({ from: map.closingTo, to: map.closingTo, kind: "add" });
	}
	spans.sort((left, right) => left.from - right.from || left.to - right.to);
	return spans;
}

function buildFrontmatterDecorations(view: EditorView, readOnly: boolean): DecorationSet {
	const builder = new RangeSetBuilder<Decoration>();
	const cursor = readOnly ? null : view.state.selection.main.head;
	for (const span of decorationSpans(view.state.doc.toString(), { readOnly, cursor })) {
		const decoration =
			span.kind === "key"
				? Decoration.mark({ class: "skfm-key" })
				: span.kind === "delim"
					? Decoration.mark({ class: "skfm-delim" })
					: span.kind === "val"
						? Decoration.mark({ class: "skfm-val" })
						: span.kind === "val-active"
							? Decoration.mark({ class: "skfm-val skfm-val-active" })
							: span.kind === "name-warn"
								? Decoration.mark({
										class: "skfm-name-warn",
										attributes: { title: span.title ?? "Skill name is invalid." }
									})
								: span.kind === "managed"
									? Decoration.line({ class: "skfm-managed" })
									: Decoration.widget({ widget: new AddFieldWidget(), side: 1 });
		builder.add(span.from, span.to, decoration);
	}
	return builder.finish();
}

const frontmatterTheme = EditorView.theme({
	// Keys stay plain YAML text, only quieted.
	".cm-content .skfm-key": { color: "var(--ink-soft)" },
	".cm-content .skfm-delim": { color: "var(--ink-faint)" },
	// Managed lines share one quiet boundary accent; text keeps its left edge.
	".cm-content .cm-line.skfm-managed": { boxShadow: "inset 3px 0 0 var(--line-strong)" },
	// Values carry a restrained resting tint that hugs the text.
	".cm-content .skfm-val": {
		backgroundColor: "color-mix(in srgb, var(--brand) 9%, transparent)",
		borderRadius: "3px",
		padding: "0 1px"
	},
	".cm-content .skfm-val:hover": {
		backgroundColor: "color-mix(in srgb, var(--brand) 18%, transparent)"
	},
	".cm-content .skfm-val-active": {
		backgroundColor: "color-mix(in srgb, var(--brand) 18%, transparent)",
		textDecoration: "underline",
		textDecorationColor: "color-mix(in srgb, var(--brand) 65%, transparent)",
		textUnderlineOffset: "2px"
	},
	".cm-content .skfm-name-warn": {
		backgroundColor: "color-mix(in srgb, var(--sun) 30%, transparent)",
		borderRadius: "3px",
		padding: "0 1px",
		textDecoration: "underline dotted",
		textDecorationColor: "var(--sun-ink)",
		textUnderlineOffset: "2px"
	},
	".cm-content .skfm-name-warn:hover": {
		backgroundColor: "color-mix(in srgb, var(--sun) 45%, transparent)"
	},
	".cm-content button.skfm-add": {
		color: "var(--ink-soft)",
		background: "transparent",
		border: "1px solid var(--line-strong)",
		borderRadius: "var(--radius-sm)",
		padding: "0 8px",
		margin: "0 0 0 8px",
		minHeight: "0",
		height: "auto",
		fontFamily: "inherit",
		fontSize: "0.85em",
		fontWeight: "600",
		lineHeight: "1.4",
		cursor: "pointer",
		whiteSpace: "nowrap"
	},
	".cm-content button.skfm-add:hover": {
		color: "var(--ink)",
		borderColor: "var(--brand-strong)",
		backgroundColor: "color-mix(in srgb, var(--brand) 10%, transparent)"
	},
	".cm-content button.skfm-add:focus-visible": { outline: "2px solid var(--brand)", outlineOffset: "1px" },
	// CodeMirror pads a line that ends with an inline widget using a break.
	// The delimiter line already has text, so only the break trailing the
	// affordance is hidden; empty lines keep theirs.
	".cm-content .cm-line > button.skfm-add + br": { display: "none" }
});

function runTabMove(view: EditorView, direction: 1 | -1): boolean {
	const move = navigateFrontmatter(view.state, direction);
	if (!move) return false;
	if (move === "add") {
		// Without the affordance (read-only) fall through to the body.
		if (focusAddButton(view)) return true;
		const body = mapFrontmatter(view.state.doc.toString()).bodyStart;
		if (body === null) return false;
		view.dispatch({ selection: { anchor: body }, scrollIntoView: true });
		return true;
	}
	view.dispatch(move);
	return true;
}

/** Inline SKILL.md frontmatter support for the shared Markdown editor. */
export function skillFrontmatter(options: { readOnly: boolean }): Extension {
	return [
		frontmatterTheme,
		Prec.high(
			keymap.of([
				{
					key: "Tab",
					run: view => runTabMove(view, 1),
					shift: view => runTabMove(view, -1)
				}
			])
		),
		autocompletion({ override: [frontmatterCompletionSource] }),
		ViewPlugin.fromClass(
			class {
				decorations: DecorationSet;
				constructor(view: EditorView) {
					this.decorations = buildFrontmatterDecorations(view, options.readOnly);
				}
				update(update: ViewUpdate) {
					if (update.docChanged || update.viewportChanged || update.selectionSet) {
						this.decorations = buildFrontmatterDecorations(update.view, options.readOnly);
					}
				}
			},
			{ decorations: plugin => plugin.decorations }
		)
	];
}

export { splitFrontmatter };
