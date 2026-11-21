import { EditorState, type TransactionSpec } from "@codemirror/state";
import { describe, expect, it } from "vitest";

function anchorOf(spec: TransactionSpec | null): number | null {
	if (!spec || !spec.selection || !("anchor" in spec.selection)) return null;
	return spec.selection.anchor;
}
import {
	addFieldEdit,
	buildFieldOptions,
	decorationSpans,
	fieldCompletionTarget,
	mapFrontmatter,
	navigateFrontmatter,
	nextStopPos,
	prevStopPos
} from "./skillFrontmatter";

const MOCKUP = "---\nname: release-notes\ndescription: Draft release notes from merged changes.\n---\n# Release notes\n";

const WITH_METADATA = "---\nname: demo\ndescription: hi\nmetadata:\n  author: ada\n---\nBody\n";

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
});

describe("Tab stops", () => {
	it("walks value starts then enters the body", () => {
		expect(nextStopPos(MOCKUP, 0)).toBe(10);
		expect(nextStopPos(MOCKUP, 10)).toBe(37);
		expect(nextStopPos(MOCKUP, 37)).toBe(82);
		expect(nextStopPos(MOCKUP, 82)).toBeNull();
		expect(nextStopPos(MOCKUP, 90)).toBeNull();
		expect(nextStopPos("# Body\n", 0)).toBeNull();
	});

	it("ends at the last value when the block is unclosed", () => {
		const text = "---\nname: half";
		expect(nextStopPos(text, 10)).toBeNull();
	});

	it("walks back out of the body and values", () => {
		expect(prevStopPos(MOCKUP, 90)).toBe(37);
		expect(prevStopPos(MOCKUP, 82)).toBe(37);
		expect(prevStopPos(MOCKUP, 37)).toBe(10);
		expect(prevStopPos(MOCKUP, 10)).toBeNull();
		expect(prevStopPos(MOCKUP, 4)).toBeNull();
	});

	it("builds transactions for editor state", () => {
		const state = EditorState.create({ doc: MOCKUP });
		expect(anchorOf(navigateFrontmatter(state, 1))).toBe(10);
		const atName = state.update({ selection: { anchor: 10 } }).state;
		expect(anchorOf(navigateFrontmatter(atName, 1))).toBe(37);
		const atDescription = state.update({ selection: { anchor: 37 } }).state;
		expect(anchorOf(navigateFrontmatter(atDescription, 1))).toBe(82);
		const inBody = state.update({ selection: { anchor: 82 } }).state;
		expect(navigateFrontmatter(inBody, 1)).toBeNull();
		expect(anchorOf(navigateFrontmatter(inBody, -1))).toBe(37);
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
	it("emits key, delimiter and affordance spans in ascending order", () => {
		const map = mapFrontmatter(MOCKUP);
		const spans = decorationSpans(map, 81, false);
		expect(spans.map(span => span.kind)).toEqual(["delim", "key", "key", "delim", "add"]);
		for (let index = 1; index < spans.length; index++) {
			expect(spans[index].from).toBeGreaterThanOrEqual(spans[index - 1].from);
		}
	});

	it("omits the affordance when read-only or unclosed", () => {
		const map = mapFrontmatter(MOCKUP);
		expect(decorationSpans(map, 81, true).map(span => span.kind)).not.toContain("add");
		const open = mapFrontmatter("---\nname: half");
		expect(decorationSpans(open, null, false).map(span => span.kind)).not.toContain("add");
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
