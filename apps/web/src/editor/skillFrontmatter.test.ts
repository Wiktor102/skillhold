import { markdown } from "@codemirror/lang-markdown";
import { EditorState, type TransactionSpec } from "@codemirror/state";
import { describe, expect, it } from "vitest";
import {
	addFieldEdit,
	buildFieldOptions,
	decorationSpans,
	fieldCompletionTarget,
	frontmatterSyntax,
	mapFrontmatter,
	navigateFrontmatter,
	nextTabTarget,
	prevTabTarget,
	type FrontmatterTabTarget
} from "./skillFrontmatter";

function caretOf(move: TransactionSpec | "add" | null): number | "add" | null {
	if (move === "add") return "add";
	if (!move || !move.selection || !("anchor" in move.selection)) return null;
	return move.selection.anchor;
}

function caret(target: FrontmatterTabTarget | null): number | "add" | null {
	if (!target) return null;
	return target.kind === "add" ? "add" : target.pos;
}

const MOCKUP = "---\nname: release-notes\ndescription: Draft release notes from merged changes.\n---\n# Release notes\n";

const WITH_METADATA = "---\nname: demo\ndescription: hi\nmetadata:\n  author: ada\n---\nBody\n";

describe("frontmatterSyntax", () => {
	it("keeps fields out of Markdown headings, even around a --- inside a value", () => {
		const block = "---\nname: demo\ndescription: |\n  one\n  ---\n  two\n---";
		const { parser } = markdown({ extensions: frontmatterSyntax }).language;
		const nodes: string[] = [];
		parser.parse(`${block}\n# Title\n`).iterate({
			enter: node => void nodes.push(`${node.name} ${node.from}-${node.to}`)
		});
		expect(nodes[1]).toBe(`Frontmatter 0-${block.length}`);
		expect(nodes[2]).toBe(`ATXHeading1 ${block.length + 1}-${block.length + 8}`);
	});
});

describe("mapFrontmatter", () => {
	it("maps the mockup to a four-line block with two value stops", () => {
		const map = mapFrontmatter(MOCKUP);
		expect(map.hasBlock).toBe(true);
		expect(map.closed).toBe(true);
		expect(map.keys).toHaveLength(2);
		expect(map.delims).toHaveLength(2);
		expect(map.valueStarts).toEqual([10, 37]);
		// The closing delimiter starts the fourth line: one short description
		// means exactly four editor line heights for frontmatter.
		expect(map.closingFrom).toBe(78);
		expect(map.bodyStart).toBe(82);
	});

	it("maps nested metadata values", () => {
		const map = mapFrontmatter(WITH_METADATA);
		expect(map.valueStarts).toHaveLength(4);
		expect(map.bodyStart).toBe(WITH_METADATA.indexOf("Body"));
	});

	it("reports no block for plain Markdown", () => {
		const map = mapFrontmatter("# Just body\n");
		expect(map.hasBlock).toBe(false);
		expect(map.valueStarts).toEqual([]);
	});

	it("leaves literal blocks without a scalar stop", () => {
		const map = mapFrontmatter("---\ndescription: |\n  kept\n---\nBody\n");
		expect(map.keys).toHaveLength(1);
		expect(map.valueStarts).toEqual([]);
	});

	it("keeps scalar content, including inner --- lines, inside the block", () => {
		const text = "---\ndescription: |\n  Release notes for:\n  ---\n  - fix a\nname: release-notes\n---\nBody\n";
		const map = mapFrontmatter(text);
		expect(map.closed).toBe(true);
		expect(map.bodyStart).toBe(text.indexOf("Body"));
		expect(map.valueStarts).toEqual([62]);
	});
});

describe("Tab stops", () => {
	it("walks value starts, the affordance, then the body", () => {
		expect(caret(nextTabTarget(MOCKUP, 0))).toBe(10);
		expect(caret(nextTabTarget(MOCKUP, 10))).toBe(37);
		expect(caret(nextTabTarget(MOCKUP, 37))).toBe("add");
		expect(caret(nextTabTarget(MOCKUP, 80))).toBe("add");
		expect(caret(nextTabTarget(MOCKUP, 81))).toBe(82);
		expect(nextTabTarget(MOCKUP, 82)).toBeNull();
		expect(nextTabTarget(MOCKUP, 90)).toBeNull();
		expect(nextTabTarget("# Body\n", 0)).toBeNull();
	});

	it("ends at the last value when the block is unclosed", () => {
		const text = "---\nname: half";
		expect(nextTabTarget(text, 10)).toBeNull();
	});

	it("walks back out of the body and values", () => {
		expect(caret(prevTabTarget(MOCKUP, 90))).toBe("add");
		expect(caret(prevTabTarget(MOCKUP, 82))).toBe("add");
		expect(caret(prevTabTarget(MOCKUP, 80))).toBe(37);
		expect(caret(prevTabTarget(MOCKUP, 37))).toBe(10);
		expect(prevTabTarget(MOCKUP, 10)).toBeNull();
		expect(prevTabTarget(MOCKUP, 4)).toBeNull();
	});

	it("builds transactions for editor state", () => {
		const state = EditorState.create({ doc: MOCKUP });
		expect(caretOf(navigateFrontmatter(state, 1))).toBe(10);
		const atName = state.update({ selection: { anchor: 10 } }).state;
		expect(caretOf(navigateFrontmatter(atName, 1))).toBe(37);
		const atDescription = state.update({ selection: { anchor: 37 } }).state;
		expect(caretOf(navigateFrontmatter(atDescription, 1))).toBe("add");
		const inBody = state.update({ selection: { anchor: 82 } }).state;
		expect(navigateFrontmatter(inBody, 1)).toBeNull();
		expect(caretOf(navigateFrontmatter(inBody, -1))).toBe("add");
		const atAdd = state.update({ selection: { anchor: 80 } }).state;
		expect(caretOf(navigateFrontmatter(atAdd, -1))).toBe(37);
	});
});

describe("fieldCompletionTarget", () => {
	it("completes a top-level prefix on a new line", () => {
		const target = fieldCompletionTarget("---\nname: demo\nlic\n---\nBody\n", 3, 3);
		expect(target).toMatchObject({ prefix: "lic", inGroup: false });
		expect(typeof target?.from).toBe("number");
	});

	it("offers nested keys under a metadata header", () => {
		const target = fieldCompletionTarget("---\nname: demo\nmetadata:\n  au\n---\nBody\n", 4, 4);
		expect(target).toMatchObject({ prefix: "au", inGroup: true });
	});

	it("treats a new line after valued fields as top-level", () => {
		const text = "---\nname: demo\n\n---\nBody\n";
		const target = fieldCompletionTarget(text, 3, 0);
		expect(target).toMatchObject({ prefix: "", inGroup: false });
	});

	it("stays out of the body, delimiters and valued text", () => {
		expect(fieldCompletionTarget(WITH_METADATA, 7, 0)).toBeNull();
		expect(fieldCompletionTarget(WITH_METADATA, 1, 3)).toBeNull();
		expect(fieldCompletionTarget(WITH_METADATA, 2, 8)).toBeNull();
		expect(fieldCompletionTarget("# Body\n", 1, 0)).toBeNull();
	});
});

describe("buildFieldOptions", () => {
	it("inserts `key: ` so values start after colon and space", () => {
		expect(buildFieldOptions("lic", false)).toEqual([
			{
				label: "license",
				detail: "Distribution license, for example MIT",
				apply: "license: "
			}
		]);
	});

	it("labels harness-specific suggestions", () => {
		const options = buildFieldOptions("", false);
		expect(options).toHaveLength(6);
		expect(options.find(option => option.label === "allowed-tools")?.detail).toContain("harness-specific");
		expect(options.find(option => option.label === "name")?.detail).not.toContain("harness-specific");
	});

	it("starts a metadata map with an indented cursor line", () => {
		expect(buildFieldOptions("met", false)).toEqual([
			{
				label: "metadata",
				detail: "Nested map, for example author and version",
				apply: "metadata:\n  "
			}
		]);
		expect(buildFieldOptions("", true).map(option => option.label)).toEqual(["author", "version"]);
	});
});

describe("decorationSpans", () => {
	it("emits keys, values, managed lines, delimiters and the affordance in order", () => {
		const spans = decorationSpans(MOCKUP, { readOnly: false, cursor: null });
		expect(spans.map(span => span.kind)).toEqual([
			"managed",
			"delim",
			"managed",
			"key",
			"val",
			"managed",
			"key",
			"val",
			"managed",
			"delim",
			"add"
		]);
		for (let index = 1; index < spans.length; index++) {
			expect(spans[index].from).toBeGreaterThanOrEqual(spans[index - 1].from);
		}
	});

	it("marks the value under the cursor active and values hug their text", () => {
		const spans = decorationSpans(MOCKUP, { readOnly: false, cursor: 12 });
		const active = spans.filter(span => span.kind === "val-active");
		expect(active).toEqual([{ from: 10, to: 23, kind: "val-active" }]);
		const idle = decorationSpans(MOCKUP, { readOnly: false, cursor: null });
		expect(idle.filter(span => span.kind === "val")).toHaveLength(2);
		expect(idle.some(span => span.kind === "val-active")).toBe(false);
	});

	it("flags an invalid skill name with a soft warning", () => {
		const spans = decorationSpans("---\nname: Release Notes\ndescription: hi\n---\nBody\n", {
			readOnly: false,
			cursor: null
		});
		const warn = spans.filter(span => span.kind === "name-warn");
		expect(warn).toHaveLength(1);
		expect(warn[0].title).toContain("lowercase");
		expect(spans.filter(span => span.kind === "val-active")).toHaveLength(0);
	});

	it("leaves valid and nested names untinted by the warning", () => {
		const good = decorationSpans(MOCKUP, { readOnly: false, cursor: null });
		expect(good.some(span => span.kind === "name-warn")).toBe(false);
		const nested = decorationSpans("---\nmetadata:\n  name: Whatever\n---\nBody\n", {
			readOnly: false,
			cursor: null
		});
		expect(nested.some(span => span.kind === "name-warn")).toBe(false);
		expect(nested.filter(span => span.kind === "val")).toHaveLength(1);
	});

	it("omits the affordance when read-only or unclosed", () => {
		expect(decorationSpans(MOCKUP, { readOnly: true, cursor: null }).map(span => span.kind)).not.toContain("add");
		const open = decorationSpans("---\nname: half", { readOnly: false, cursor: null });
		expect(open.map(span => span.kind)).not.toContain("add");
		expect(open.filter(span => span.kind === "managed")).toHaveLength(2);
	});
});

describe("addFieldEdit", () => {
	it("opens a blank line above the closing delimiter", () => {
		expect(addFieldEdit(MOCKUP)).toEqual({ from: 78, insert: "\n" });
	});

	it("has no target without a closed block", () => {
		expect(addFieldEdit("---\nname: half")).toBeNull();
		expect(addFieldEdit("# Body\n")).toBeNull();
	});
});
