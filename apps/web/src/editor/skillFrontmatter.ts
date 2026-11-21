// Inline frontmatter affordances for SKILL.md, rendered inside the existing
// Markdown editor. The document stays plain text: decorations only tint keys
// and delimiters, Tab walks value starts, and completion inserts `key: `
// lines. Nothing is rewritten, so comments, order, unknown keys, nested
// blocks, invalid drafts and the body survive every edit. All position logic
// below is pure over `\n`-separated document text, which is how CodeMirror
// hands the buffer to extensions.

import { autocompletion, startCompletion, type CompletionContext, type CompletionResult } from "@codemirror/autocomplete";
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
	isFrontmatterDelimiter,
	splitFrontmatter
} from "./frontmatter";

export interface FrontmatterSpan {
	from: number;
	to: number;
}

export interface FrontmatterMap {
	hasBlock: boolean;
	closed: boolean;
	/** Key spans for the subtle tint. */
	keys: FrontmatterSpan[];
	/** Whole delimiter lines. */
	delims: FrontmatterSpan[];
	/** Caret stops at the start of each scalar value. */
	valueStarts: number[];
	/** Start offset of the closing delimiter line, or null when unclosed. */
	closingFrom: number | null;
	/** First body offset, or null when there is no body. */
	bodyStart: number | null;
}

const EMPTY_MAP: FrontmatterMap = {
	hasBlock: false,
	closed: false,
	keys: [],
	delims: [],
	valueStarts: [],
	closingFrom: null,
	bodyStart: null
};

function valueStartOnLine(line: string, lineStart: number): number | null {
	const field = FIELD_PATTERN.exec(line) ?? NESTED_PATTERN.exec(line);
	if (!field) return null;
	const rest = field[field.length - 1];
	// Literal and folded markers own the following lines; leave them alone.
	if (/^\s*[|>]\s*(#.*)?$/.test(rest)) return null;
	const colon = line.indexOf(":");
	let start = lineStart + colon + 1;
	while (start < lineStart + line.length && (line[start - lineStart] === " " || line[start - lineStart] === "\t")) {
		start++;
	}
	return start;
}

function keySpanOnLine(line: string, lineStart: number): FrontmatterSpan | null {
	const field = FIELD_PATTERN.exec(line);
	if (field) return { from: lineStart, to: lineStart + field[1].length };
	const nested = NESTED_PATTERN.exec(line);
	if (nested) return { from: lineStart + nested[1].length, to: lineStart + nested[1].length + nested[2].length };
	return null;
}

/** Locate keys, delimiters, Tab stops and the body entry of a document. */
export function mapFrontmatter(text: string): FrontmatterMap {
	const lines = text.split("\n");
	if (lines.length === 0 || lines[0].trim() !== "---") return EMPTY_MAP;
	let closingIndex = -1;
	for (let index = 1; index < lines.length; index++) {
		if (isFrontmatterDelimiter(lines[index])) {
			closingIndex = index;
			break;
		}
	}
	const closed = closingIndex >= 0;
	const blockEnd = closed ? closingIndex : lines.length;
	const keys: FrontmatterSpan[] = [];
	const delims: FrontmatterSpan[] = [];
	const valueStarts: number[] = [];
	let offset = 0;
	for (let index = 0; index < lines.length; index++) {
		const line = lines[index];
		const lineStart = offset;
		if (index === 0 || (closed && index === closingIndex)) {
			delims.push({ from: lineStart, to: lineStart + line.length });
		} else if (index < blockEnd) {
			const key = keySpanOnLine(line, lineStart);
			if (key) keys.push(key);
			const valueStart = valueStartOnLine(line, lineStart);
			if (valueStart !== null) valueStarts.push(valueStart);
		}
		offset += line.length + 1;
	}
	let closingFrom: number | null = null;
	let bodyStart: number | null = null;
	if (closed) {
		closingFrom = delims[1].from;
		const closingLength = lines[closingIndex].length;
		bodyStart = closingFrom + closingLength + 1;
		if (bodyStart > text.length) bodyStart = text.length;
	}
	return { hasBlock: true, closed, keys, delims, valueStarts, closingFrom, bodyStart };
}

/** Next caret target while walking frontmatter values, then into the body. */
export function nextStopPos(text: string, pos: number): number | null {
	const map = mapFrontmatter(text);
	if (!map.hasBlock) return null;
	for (const stop of map.valueStarts) {
		if (stop > pos) return stop;
	}
	if (map.closed && map.bodyStart !== null && pos < map.bodyStart) return map.bodyStart;
	return null;
}

/** Previous caret target while walking back out of the body or values. */
export function prevStopPos(text: string, pos: number): number | null {
	const map = mapFrontmatter(text);
	if (!map.hasBlock) return null;
	let target: number | null = null;
	for (const stop of map.valueStarts) {
		if (stop < pos) target = stop;
		else break;
	}
	return target;
}

/** Build a Tab/Shift-Tab transaction, or null when the editor should handle the key. */
export function navigateFrontmatter(state: EditorState, direction: 1 | -1): TransactionSpec | null {
	const target =
		direction === 1
			? nextStopPos(state.doc.toString(), state.selection.main.head)
			: prevStopPos(state.doc.toString(), state.selection.main.head);
	if (target === null) return null;
	return { selection: { anchor: target }, scrollIntoView: true };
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
	let closingIndex = -1;
	for (let index = 1; index < lines.length; index++) {
		if (isFrontmatterDelimiter(lines[index])) {
			closingIndex = index;
			break;
		}
	}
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
		button.textContent = "+";
		button.title = "Add field";
		button.setAttribute("aria-label", "Add frontmatter field");
		button.addEventListener("mousedown", event => {
			event.preventDefault();
			event.stopPropagation();
			const edit = addFieldEdit(view.state.doc.toString());
			if (!edit) return;
			view.dispatch({ changes: { from: edit.from, insert: edit.insert }, selection: { anchor: edit.from } });
			view.focus();
			startCompletion(view);
		});
		return button;
	}
	eq(): boolean {
		return true;
	}
}

export type FrontmatterDecorationKind = "key" | "delim" | "add";

export interface FrontmatterDecorationSpan {
	from: number;
	to: number;
	kind: FrontmatterDecorationKind;
}

/** Decoration spans in the ascending order RangeSetBuilder requires. */
export function decorationSpans(
	map: FrontmatterMap,
	closingTo: number | null,
	readOnly: boolean
): FrontmatterDecorationSpan[] {
	const spans: FrontmatterDecorationSpan[] = [];
	for (const span of map.keys) spans.push({ from: span.from, to: span.to, kind: "key" });
	for (const span of map.delims) spans.push({ from: span.from, to: span.to, kind: "delim" });
	if (!readOnly && closingTo !== null) spans.push({ from: closingTo, to: closingTo, kind: "add" });
	spans.sort((left, right) => left.from - right.from || left.to - right.to);
	return spans;
}

function buildFrontmatterDecorations(view: EditorView, readOnly: boolean): DecorationSet {
	const map = mapFrontmatter(view.state.doc.toString());
	const closingTo = map.closingFrom === null ? null : view.state.doc.lineAt(map.closingFrom).to;
	const builder = new RangeSetBuilder<Decoration>();
	for (const span of decorationSpans(map, closingTo, readOnly)) {
		const decoration =
			span.kind === "key"
				? Decoration.mark({ class: "skfm-key" })
				: span.kind === "delim"
					? Decoration.mark({ class: "skfm-delim" })
					: Decoration.widget({ widget: new AddFieldWidget(), side: 1 });
		builder.add(span.from, span.to, decoration);
	}
	return builder.finish();
}

const frontmatterTheme = EditorView.theme({
	".cm-content .skfm-key": { color: "var(--ink-soft)" },
	".cm-content .skfm-delim": { color: "var(--ink-faint)" },
	".cm-content button.skfm-add": {
		color: "var(--ink-soft)",
		background: "transparent",
		border: "0",
		padding: "0 0.4rem",
		margin: "0",
		minHeight: "0",
		height: "auto",
		font: "inherit",
		fontWeight: "400",
		lineHeight: "inherit",
		cursor: "pointer"
	},
	".cm-content button.skfm-add:hover": { color: "var(--brand-strong)" },
	".cm-content button.skfm-add:focus-visible": { outline: "2px solid var(--brand)", outlineOffset: "1px" },
	// CodeMirror pads a line that ends with an inline widget using a break.
	// The delimiter line already has text, so only the break trailing the
	// affordance is hidden; empty lines keep theirs.
	".cm-content .cm-line > button.skfm-add + br": { display: "none" }
});

/** Inline SKILL.md frontmatter support for the shared Markdown editor. */
export function skillFrontmatter(options: { readOnly: boolean }): Extension {
	return [
		frontmatterTheme,
		Prec.high(
			keymap.of([
				{
					key: "Tab",
					run: view => {
						const spec = navigateFrontmatter(view.state, 1);
						if (!spec) return false;
						view.dispatch(spec);
						return true;
					},
					shift: view => {
						const spec = navigateFrontmatter(view.state, -1);
						if (!spec) return false;
						view.dispatch(spec);
						return true;
					}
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
					if (update.docChanged || update.viewportChanged) {
						this.decorations = buildFrontmatterDecorations(update.view, options.readOnly);
					}
				}
			},
			{ decorations: plugin => plugin.decorations }
		)
	];
}

export { splitFrontmatter };
