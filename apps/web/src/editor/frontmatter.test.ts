import { describe, expect, it } from "vitest";
import {
	FRONTMATTER_SUGGESTIONS,
	displayScalar,
	insertFrontmatterTemplate,
	isValidFrontmatterKey,
	parseFrontmatterItems,
	replaceFrontmatterBody,
	serializeFrontmatterItems,
	serializeScalar,
	spliceFrontmatterBlock,
	splitFrontmatter
} from "./frontmatter";

describe("splitFrontmatter", () => {
	it("splits block, closing delimiter and body", () => {
		const split = splitFrontmatter("---\nname: demo\ndescription: hi\n---\n\n# Body\n");
		expect(split.hasBlock).toBe(true);
		expect(split.closed).toBe(true);
		expect(split.blockLines).toEqual(["name: demo", "description: hi"]);
		expect(split.body).toBe("\n# Body\n");
	});

	it("reports files without a block", () => {
		const split = splitFrontmatter("# Just body\n");
		expect(split.hasBlock).toBe(false);
		expect(split.body).toBe("# Just body\n");
	});

	it("keeps unclosed in-progress drafts as a block with no body", () => {
		const split = splitFrontmatter("---\nname: half-written");
		expect(split.hasBlock).toBe(true);
		expect(split.closed).toBe(false);
		expect(split.blockLines).toEqual(["name: half-written"]);
		expect(split.body).toBe("");
	});

	it("accepts ... as the closing delimiter", () => {
		const split = splitFrontmatter("---\nname: demo\n...\nBody\n");
		expect(split.closed).toBe(true);
		expect(split.body).toBe("Body\n");
	});

	it("preserves CRLF endings and the BOM", () => {
		const split = splitFrontmatter("﻿---\r\nname: demo\r\n---\r\nBody\r\n");
		expect(split.hasBlock).toBe(true);
		expect(split.lineEnding).toBe("\r\n");
		expect(split.bom).toBe("﻿");
		expect(split.body).toBe("Body\r\n");
	});
});

describe("parseFrontmatterItems", () => {
	it("parses scalar fields and keeps comments, blanks and order", () => {
		const items = parseFrontmatterItems(["# top", "", "name: demo", "description: hi", "", "# tail"]);
		expect(items.map(item => item.kind)).toEqual(["raw", "field", "field", "raw"]);
		expect(items[1]).toMatchObject({ kind: "field", key: "name", value: "demo" });
	});

	it("unquotes quoted scalars for display", () => {
		expect(displayScalar('"say: \\"hi\\""')).toBe('say: "hi"');
		expect(displayScalar("'it''s'")).toBe("it's");
		expect(displayScalar("plain # kept")).toBe("plain # kept");
	});

	it("groups nested metadata entries under their header", () => {
		const items = parseFrontmatterItems(["metadata:", "  author: ada", "  version: 1"]);
		expect(items).toHaveLength(1);
		expect(items[0]).toMatchObject({
			kind: "group",
			key: "metadata",
			children: [
				{ key: "author", value: "ada" },
				{ key: "version", value: "1" }
			]
		});
	});

	it("keeps literal blocks, lists and continuations verbatim", () => {
		const lines = ["description: |", "  line one", "  line two", "tags:", "  - a", "  - b", "name: demo", "  stray"];
		const items = parseFrontmatterItems(lines);
		expect(items.map(item => item.kind)).toEqual(["raw", "raw", "raw"]);
		expect(items.flatMap(item => (item.kind === "raw" ? item.lines : []))).toEqual(lines);
	});

	it("keeps unknown keys and invalid lines as editable fields or verbatim runs", () => {
		const items = parseFrontmatterItems(["custom: 1", "not a field", "name: demo"]);
		expect(items.map(item => item.kind)).toEqual(["field", "raw", "field"]);
		expect(items[0]).toMatchObject({ key: "custom", value: "1" });
	});
});

describe("serializeFrontmatterItems", () => {
	it("round-trips untouched items byte-identically", () => {
		const lines = [
			"# comment",
			'name: "demo: quoted"',
			"description: hi # note",
			"",
			"metadata:",
			"  author: ada",
			"custom: 1",
			"description: |",
			"  kept"
		];
		expect(serializeFrontmatterItems(parseFrontmatterItems(lines))).toEqual(lines);
	});

	it("quotes edited values only when YAML needs it", () => {
		expect(serializeScalar("plain")).toBe("plain");
		expect(serializeScalar("say: hi")).toBe('"say: hi"');
		expect(serializeScalar("trailing ")).toBe('"trailing "');
		expect(serializeScalar("")).toBe("");
	});

	it("serializes an edited field canonically and leaves neighbors verbatim", () => {
		const items = parseFrontmatterItems(['name: "demo"', "description: hi"]);
		const edited = items.map(item =>
			item.kind === "field" && item.key === "name" ? { ...item, value: "a: b", edited: true } : item
		);
		expect(serializeFrontmatterItems(edited)).toEqual(['name: "a: b"', "description: hi"]);
	});
});

describe("spliceFrontmatterBlock", () => {
	const text = "---\nname: demo\n# kept\n---\n\n# Body stays\n";

	it("preserves comments, order and body across edits", () => {
		const split = splitFrontmatter(text);
		const items = parseFrontmatterItems(split.blockLines);
		const next = items.map(item =>
			item.kind === "field" && item.key === "name" ? { ...item, value: "renamed", edited: true } : item
		);
		expect(spliceFrontmatterBlock(split, serializeFrontmatterItems(next))).toBe(
			"---\nname: renamed\n# kept\n---\n\n# Body stays\n"
		);
	});

	it("keeps unclosed drafts unclosed", () => {
		const split = splitFrontmatter("---\nname: demo");
		expect(spliceFrontmatterBlock(split, ["name: other"])).toBe("---\nname: other\n");
	});

	it("replaces only the body", () => {
		const split = splitFrontmatter(text);
		expect(replaceFrontmatterBody(split, "# New\n")).toBe("---\nname: demo\n# kept\n---\n# New\n");
	});

	it("closes an unclosed block when body text is added", () => {
		const split = splitFrontmatter("---\nname: demo");
		expect(replaceFrontmatterBody(split, "Body\n")).toBe("---\nname: demo\n---\nBody\n");
	});
});

describe("insertFrontmatterTemplate", () => {
	it("creates a minimal four-line block for empty skills", () => {
		expect(insertFrontmatterTemplate("")).toBe("---\nname:\ndescription:\n---\n");
	});

	it("keeps existing body text below the template", () => {
		expect(insertFrontmatterTemplate("# Body\n")).toBe("---\nname:\ndescription:\n---\n\n# Body\n");
	});

	it("leaves files with a block untouched", () => {
		expect(insertFrontmatterTemplate("---\nname: x\n---\nBody")).toBe("---\nname: x\n---\nBody");
	});
});

describe("skill creation template", () => {
	it("matches the LibraryPage template plus a body-only edit", () => {
		// Mirrors the SKILL.md template in LibraryPage.create and the body-only
		// code pane edit used by the skill-library browser check.
		const name = "browser-skill";
		const description = "Synthetic browser acceptance";
		const created = `---\nname: ${name}\ndescription: ${JSON.stringify(description)}\n---\n\n# ${name}\n\n`;
		const split = splitFrontmatter(created);
		expect(split.hasBlock).toBe(true);
		expect(replaceFrontmatterBody(split, "# Shared edit from the browser\n")).toBe(
			'---\nname: browser-skill\ndescription: "Synthetic browser acceptance"\n---\n# Shared edit from the browser\n'
		);
	});
});

describe("suggestions", () => {
	it("covers the required keys and labels harness-specific entries", () => {
		const keys = new Map(FRONTMATTER_SUGGESTIONS.map(entry => [entry.key, entry]));
		for (const key of ["name", "description", "license", "compatibility", "allowed-tools", "metadata"]) {
			expect(keys.has(key)).toBe(true);
			expect(isValidFrontmatterKey(key)).toBe(true);
		}
		expect(keys.get("allowed-tools")?.harnessSpecific).toBe(true);
		expect(keys.get("compatibility")?.harnessSpecific).toBe(true);
		expect(keys.get("name")?.harnessSpecific).toBe(false);
	});

	it("validates key spellings", () => {
		expect(isValidFrontmatterKey("custom-key_1.x")).toBe(true);
		expect(isValidFrontmatterKey("has space")).toBe(false);
		expect(isValidFrontmatterKey("")).toBe(false);
	});
});
