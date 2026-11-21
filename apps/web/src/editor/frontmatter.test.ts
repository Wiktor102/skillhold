import { describe, expect, it } from "vitest";
import {
	FRONTMATTER_SUGGESTIONS,
	NESTED_METADATA_SUGGESTIONS,
	isFrontmatterDelimiter,
	isValidFrontmatterKey,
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

describe("isFrontmatterDelimiter", () => {
	it("matches --- and ... with surrounding whitespace", () => {
		expect(isFrontmatterDelimiter("---")).toBe(true);
		expect(isFrontmatterDelimiter("  ...  ")).toBe(true);
		expect(isFrontmatterDelimiter("----")).toBe(false);
		expect(isFrontmatterDelimiter("name: x")).toBe(false);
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

	it("offers nested metadata keys", () => {
		const keys = NESTED_METADATA_SUGGESTIONS.map(entry => entry.key);
		expect(keys).toContain("author");
		expect(keys).toContain("version");
	});

	it("validates key spellings", () => {
		expect(isValidFrontmatterKey("custom-key_1.x")).toBe(true);
		expect(isValidFrontmatterKey("has space")).toBe(false);
		expect(isValidFrontmatterKey("")).toBe(false);
	});
});
