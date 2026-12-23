import { describe, expect, it } from "vitest";
import { compareVersions, type ComparedRow } from "./compareVersions";
import { textFile } from "./files";
import type { LibraryFileInput } from "../api/library";

const version = (...files: LibraryFileInput[]) => ({
	skillId: "skill",
	revisionId: "revision",
	name: "skill",
	isTombstone: false,
	files
});
const text = (row: ComparedRow) =>
	"unchanged" in row
		? row.unchanged
		: [row.left, row.right].map(line =>
				line ? line.segments.map(part => (part.changed ? `[${part.text}]` : part.text)).join("") : null
			);

describe("version comparison", () => {
	it("marks an inserted list item as a whole, including the number it shares with the old one", () => {
		const [file] = compareVersions(
			version(textFile("SKILL.md", "1. Read the diff once.\n2. Run the tests.\n")),
			version(textFile("SKILL.md", "1. Read the diff twice.\n2. Check error handling.\n3. Run the tests.\n"))
		);
		expect(file.rows?.map(text)).toEqual([
			["1. Read the diff [once].", "1. Read the diff [twice]."],
			["2. Run the tests.", "[2. Check error handling.]"],
			[null, "3. Run the tests."]
		]);
	});

	it("lines up changed lines, marks the words that differ and folds shared text", () => {
		const shared = Array.from({ length: 9 }, (_, index) => `shared ${index}`).join("\n");
		const [file, ...rest] = compareVersions(
			version(textFile("SKILL.md", `${shared}\nRead the diff once.\nend\n`), textFile("same.md", "same")),
			version(textFile("SKILL.md", `${shared}\nRead the diff twice.\nadded\nend\n`), textFile("same.md", "same"))
		);
		expect(rest).toEqual([]);
		expect(file.changedLines).toBe(2);
		expect(file.rows?.map(text)).toEqual([
			["shared 7", "shared 7"],
			["shared 8", "shared 8"],
			["Read the diff [once.]", "Read the diff [twice.]"],
			[null, "added"]
		]);
	});
	it("notes the lines skipped between two changes", () => {
		const between = Array.from({ length: 6 }, (_, index) => `same ${index}`).join("\n");
		const [file] = compareVersions(
			version(textFile("a", `one\n${between}\nend`)),
			version(textFile("a", `1\n${between}\n2`))
		);
		expect(file.rows?.slice(1, -1).map(text)).toEqual([4, ["same 4", "same 4"], ["same 5", "same 5"]]);
	});
	it("handles changes at the very start and end of a file", () => {
		const [file] = compareVersions(version(textFile("a", "one\ntwo")), version(textFile("a", "zero\none\ntwo\nthree")));
		expect(file.rows?.map(text)).toEqual([
			[null, "zero"],
			["one", "one"],
			["two", "two"],
			[null, "three"]
		]);
	});
	it("shows added and removed files in full on the side that has them", () => {
		const files = compareVersions(version(textFile("old.md", "gone\n")), version(textFile("new.md", "a\nb\n")));
		expect(files.map(file => [file.path, !!file.left, !!file.right, file.rows?.map(text)])).toEqual([
			[
				"new.md",
				false,
				true,
				[
					[null, "a"],
					[null, "b"]
				]
			],
			["old.md", true, false, [["gone", null]]]
		]);
	});
	it("compares everything against a missing or deleted version", () => {
		expect(compareVersions(null, version(textFile("a", "x"))).map(file => file.path)).toEqual(["a"]);
		expect(compareVersions(version(textFile("a", "x")), version())[0].right).toBeUndefined();
	});
	it("reports binary, executable and line-ending differences without inventing lines", () => {
		const binary = (contentBase64: string) => ({ relativePath: "a.bin", contentBase64, isExecutable: false });
		const script = textFile("run.sh", "echo\n");
		const [bin, ending, run] = compareVersions(
			version(binary("/wAB"), textFile("ending.md", "a\nb\n"), script),
			version(binary("/wAC"), textFile("ending.md", "a\r\nb\r\n"), { ...script, isExecutable: true })
		);
		expect(bin.rows).toBeUndefined();
		expect(ending).toMatchObject({ rows: [], changedLines: 0, executableChanged: false });
		expect(run).toMatchObject({ rows: [], changedLines: 0, executableChanged: true });
	});
});
