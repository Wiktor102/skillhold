import { describe, expect, it } from "vitest";
import {
	FRONTMATTER_SUGGESTIONS,
	NESTED_METADATA_SUGGESTIONS,
	findFrontmatterClose,
	frontmatterDescription,
	isFrontmatterDelimiter,
	isValidFrontmatterKey,
	splitFrontmatter,
	validateSkillName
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

	it("does not truncate on --- inside a literal block scalar", () => {
		const text =
			"---\ndescription: |\n  Release notes for:\n  ---\n  - fix a\n  - fix b\nname: release-notes\n---\nBody\n";
		const split = splitFrontmatter(text);
		expect(split.closed).toBe(true);
		expect(split.blockLines).toEqual([
			"description: |",
			"  Release notes for:",
			"  ---",
			"  - fix a",
			"  - fix b",
			"name: release-notes"
		]);
		expect(split.body).toBe("Body\n");
	});

	it("does not truncate on --- inside a literal block scalar under a quoted key", () => {
		const text = '---\nname: demo\n"my key": |\n  first line\n  ---\n  second line\n---\n# Body text\n';
		const split = splitFrontmatter(text);
		expect(split.closed).toBe(true);
		expect(split.blockLines).toEqual(["name: demo", '"my key": |', "  first line", "  ---", "  second line"]);
		expect(split.body).toBe("# Body text\n");
	});
});

describe("findFrontmatterClose", () => {
	it("closes at the first top-level delimiter", () => {
		expect(findFrontmatterClose(["---", "name: demo", "---", "Body"])).toBe(2);
		expect(findFrontmatterClose(["---", "name: demo", "...", "Body"])).toBe(2);
		expect(findFrontmatterClose(["# Body"])).toBe(-1);
	});

	it("skips delimiters inside literal and folded block scalars", () => {
		const lines = [
			"---",
			"description: |",
			"  Release notes for:",
			"  ---",
			"  - fix a",
			"  - fix b",
			"name: release-notes",
			"---",
			"Body"
		];
		expect(findFrontmatterClose(lines)).toBe(7);
	});

	it("honours folded markers, chomping variants and trailing comments", () => {
		expect(findFrontmatterClose(["---", "description: >", "  wrapped", "---", "Body"])).toBe(3);
		expect(findFrontmatterClose(["---", "description: |- # note", "  ---", "---", "Body"])).toBe(3);
		expect(findFrontmatterClose(["---", "description: |+2", "  ---", "---", "Body"])).toBe(3);
	});

	it("resumes delimiter detection after the scalar dedents", () => {
		const lines = ["---", "description: |", "  kept", "name: demo", "...", "Body"];
		expect(findFrontmatterClose(lines)).toBe(4);
	});

	it("keeps blank lines inside the scalar without closing", () => {
		const lines = ["---", "description: |", "  kept", "", "  more", "---", "Body"];
		expect(findFrontmatterClose(lines)).toBe(5);
	});

	it("still closes on unindented delimiters", () => {
		expect(findFrontmatterClose(["---", "description: |", "  kept", "---", "Body"])).toBe(3);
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

describe("validateSkillName", () => {
	it("accepts spec-valid slugs", () => {
		expect(validateSkillName("release-notes")).toBeNull();
		expect(validateSkillName("skill2go")).toBeNull();
		expect(validateSkillName("a")).toBeNull();
		expect(validateSkillName("")).toBeNull();
		expect(validateSkillName("  spaced  ")).toBeNull();
		expect(validateSkillName('"quoted-slug"')).toBeNull();
		expect(validateSkillName("'quoted-slug'")).toBeNull();
	});

	it("rejects characters outside lowercase letters, digits and hyphens", () => {
		expect(validateSkillName("Release-Notes")).toContain("lowercase");
		expect(validateSkillName("my_skill")).toContain("lowercase");
		expect(validateSkillName("my.skill")).toContain("lowercase");
		expect(validateSkillName("my skill")).toContain("lowercase");
		expect(validateSkillName('"My Skill"')).toContain("lowercase");
	});

	it("rejects edge hyphens, doublings and overlength names", () => {
		expect(validateSkillName("-leading")).toContain("must not start or end");
		expect(validateSkillName("trailing-")).toContain("must not start or end");
		expect(validateSkillName("double--hyphen")).toContain("consecutive");
		expect(validateSkillName("x".repeat(65))).toContain("64 characters");
		expect(validateSkillName("x".repeat(64))).toBeNull();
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

describe("frontmatterDescription", () => {
	it("reads plain, double-quoted and single-quoted descriptions", () => {
		expect(frontmatterDescription("---\nname: a\ndescription: Plain words\n---\n")).toBe("Plain words");
		expect(frontmatterDescription('---\ndescription: "Say \\"hi\\""\n---\n')).toBe('Say "hi"');
		expect(frontmatterDescription("---\ndescription: 'It''s fine'\n---\n")).toBe("It's fine");
	});

	it.each([
		["description: >\n  First line.\n  Second line.", "First line. Second line."],
		["description: |+2 # comment\n  First line.\n\n    Second line.", "First line. Second line."],
		[
			"description: >\n  Use for:\n  description: other\n  # kept\n  ---\n  end",
			"Use for: description: other # kept --- end"
		],
		["description: Plain text\n  that: continues\n  # a comment\n  here", "Plain text that: continues here"],
		["description:\n  On the next line", "On the next line"],
		['description: "Quoted\n  # text"', "Quoted # text"],
		["description: 'It''s\n  quoted'", "It's quoted"]
	])("reads %j as one line", (field, expected) => {
		expect(frontmatterDescription(`---\nname: a\n${field}\nlicense: MIT\n---\n`)).toBe(expected);
	});

	it("skips missing, empty, unsupported and unclosed descriptions", () => {
		expect(frontmatterDescription("# No front matter")).toBeUndefined();
		expect(frontmatterDescription("---\ndescription: >\nname: a\n---\n")).toBeUndefined();
		expect(frontmatterDescription("---\ndescription: [a, b]\n---\n")).toBeUndefined();
		expect(frontmatterDescription("---\ndescription:\n  nested: value\n---\n")).toBeUndefined();
		expect(frontmatterDescription("---\nmetadata:\n  description: other\n---\n")).toBeUndefined();
		expect(frontmatterDescription("---\ndescription: open")).toBeUndefined();
	});
});
