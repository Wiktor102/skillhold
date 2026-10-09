import assert from "node:assert/strict";
import { spawnSync } from "node:child_process";
import { cpSync, mkdirSync, mkdtempSync, readFileSync, rmSync, symlinkSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { dirname, join, resolve } from "node:path";
import { fileURLToPath } from "node:url";
import test from "node:test";

const root = resolve(dirname(fileURLToPath(import.meta.url)), "../..");

function fixture(t) {
	const directory = mkdtempSync(join(tmpdir(), "skillhold-format-hook-"));
	t.after(() => rmSync(directory, { recursive: true, force: true }));
	const env = {
		...process.env,
		HUSKY: "1",
		HUSKY_USE_TTY: "0",
		GIT_CONFIG_GLOBAL: process.platform === "win32" ? "NUL" : "/dev/null",
		GIT_CONFIG_NOSYSTEM: "1"
	};
	delete env.GIT_INDEX_FILE;
	delete env.GIT_DIR;
	delete env.GIT_WORK_TREE;
	const run = (command, args, overrides = {}) =>
		spawnSync(command, args, { cwd: directory, env: { ...env, ...overrides }, encoding: "utf8" });
	const git = (...args) => {
		const result = run("git", args);
		assert.equal(result.status, 0, result.stderr + result.stdout);
		return result.stdout;
	};
	git("init", "--quiet");
	git("config", "user.email", "format-fixture@example.invalid");
	git("config", "user.name", "Format fixture");
	git("config", "commit.gpgsign", "false");
	git("config", "core.autocrlf", "false");
	for (const file of [".gitattributes", ".husky/pre-commit", "lint-staged.config.mjs", "scripts/format-dotnet.mjs"]) {
		mkdirSync(dirname(join(directory, file)), { recursive: true });
		cpSync(join(root, file), join(directory, file));
	}
	writeFileSync(join(directory, "package.json"), '{"private":true}\n');
	writeFileSync(join(directory, ".gitignore"), "node_modules\n.husky/_/\n");
	writeFileSync(
		join(directory, ".prettierrc.json"),
		JSON.stringify({ useTabs: true, tabWidth: 4, arrowParens: "avoid", trailingComma: "none", printWidth: 125 })
	);
	writeFileSync(join(directory, "partial.js"), 'const first = "base";\n\nconst last = "base";\n');
	git("add", ".");
	const initial = run("git", ["commit", "--quiet", "-m", "fixture baseline"], { HUSKY: "0" });
	assert.equal(initial.status, 0, initial.stderr);
	symlinkSync(
		join(root, "node_modules"),
		join(directory, "node_modules"),
		process.platform === "win32" ? "junction" : "dir"
	);
	const install = run(process.execPath, [join(root, "node_modules/husky/bin.js")]);
	assert.equal(install.status, 0, install.stderr);
	assert.equal(git("config", "core.hooksPath").trim(), ".husky/_");
	return {
		directory,
		run,
		git,
		write: (file, contents) => writeFileSync(join(directory, file), contents),
		read: file => readFileSync(join(directory, file), "utf8")
	};
}

function commit(f) {
	return f.run("git", ["commit", "--quiet", "-m", "format fixture"]);
}

test("commit formats a file list larger than the Windows command-line limit", t => {
	const f = fixture(t);
	const names = Array.from({ length: 180 }, (_, index) => `${"long-file-name-".repeat(11)}${index}.js`);
	for (const file of names) f.write(file, "const value={staged:true}\n");
	f.git("add", ".");
	const result = commit(f);
	assert.equal(result.status, 0, result.stderr + result.stdout);
	const changed = f.git("diff", "HEAD^", "HEAD", "--name-only").trim().split("\n");
	assert.equal(changed.length, names.length);
	for (const file of [names[0], names.at(-1)]) {
		assert.equal(f.git("show", `HEAD:${file}`), "const value = { staged: true };\n");
	}
});

test("commit formats odd filenames and preserves partially staged edits", t => {
	const f = fixture(t);
	const odd = `odd 'quote' [brackets] $cash.js`;
	f.write(odd, "const odd={value:'staged'}\n");
	f.write("partial.js", 'const first={value:"staged"}\n\nconst last = "base";\n');
	f.git("add", "--", odd, "partial.js");
	f.write("partial.js", 'const first={value:"staged"}\n\nconst last = "unstaged";\n');
	const result = commit(f);
	assert.equal(result.status, 0, result.stderr + result.stdout);
	assert.equal(f.git("show", `HEAD:${odd}`), 'const odd = { value: "staged" };\n');
	assert.equal(f.git("show", "HEAD:partial.js"), 'const first = { value: "staged" };\n\nconst last = "base";\n');
	assert.equal(f.read("partial.js"), 'const first = { value: "staged" };\n\nconst last = "unstaged";\n');
	assert.equal(f.git("diff", "--cached"), "");
	assert.match(f.git("diff"), /unstaged/);
});

test("syntax failure rejects commit and restores index and working tree", t => {
	const f = fixture(t);
	f.write("valid.js", "const valid={value:1}\n");
	f.write("invalid.ts", "const =\n");
	f.git("add", "valid.js", "invalid.ts");
	const beforeHead = f.git("rev-parse", "HEAD");
	const beforeIndex = f.git("diff", "--cached", "--binary");
	const result = commit(f);
	assert.notEqual(result.status, 0);
	assert.equal(f.git("rev-parse", "HEAD"), beforeHead);
	assert.equal(f.git("diff", "--cached", "--binary"), beforeIndex);
	assert.equal(f.read("valid.js"), "const valid={value:1}\n");
	assert.equal(f.read("invalid.ts"), "const =\n");
});

test(
	"C# formatter failure rolls back already formatted JS and preserves unstaged bytes",
	{ skip: process.platform === "win32" },
	t => {
		const f = fixture(t);
		const tools = mkdtempSync(join(tmpdir(), "skillhold-format-tools-"));
		t.after(() => rmSync(tools, { recursive: true, force: true }));
		writeFileSync(join(tools, "dotnet"), '#!/bin/sh\nprintf "synthetic SDK failure\\n" >&2\nexit 42\n', { mode: 0o755 });
		f.write("valid.js", "const valid={value:1}\n");
		f.write("odd 'C#'.cs", "class Fixture { }\r\n");
		f.git("add", "--", "valid.js", "odd 'C#'.cs");
		f.write("partial.js", 'const first = "base";\n\nconst last = "unstaged";\n');
		const beforeHead = f.git("rev-parse", "HEAD");
		const beforeIndex = f.git("diff", "--cached", "--binary");
		const result = f.run("git", ["commit", "--quiet", "-m", "must fail"], { PATH: tools + ":" + process.env.PATH });
		assert.notEqual(result.status, 0);
		assert.match(result.stderr + result.stdout, /synthetic SDK failure/);
		assert.equal(f.git("rev-parse", "HEAD"), beforeHead);
		assert.equal(f.git("diff", "--cached", "--binary"), beforeIndex);
		assert.equal(f.read("valid.js"), "const valid={value:1}\n");
		assert.equal(f.read("odd 'C#'.cs"), "class Fixture { }\r\n");
		assert.match(f.read("partial.js"), /unstaged/);
	}
);

test("missing SDK rejects a C# commit without changing the index", { skip: process.platform === "win32" }, t => {
	const f = fixture(t);
	const tools = mkdtempSync(join(tmpdir(), "skillhold-without-sdk-"));
	t.after(() => rmSync(tools, { recursive: true, force: true }));
	for (const command of ["node", "pnpm", "git", "sh", "basename", "dirname", "sed", "uname"]) {
		const location = spawnSync("which", [command], { encoding: "utf8" });
		assert.equal(location.status, 0, location.stderr);
		symlinkSync(location.stdout.trim(), join(tools, command));
	}
	f.write("missing sdk.cs", "class Fixture { }\n");
	f.git("add", "--", "missing sdk.cs");
	const beforeHead = f.git("rev-parse", "HEAD");
	const beforeIndex = f.git("diff", "--cached", "--binary");
	const result = f.run("git", ["commit", "--quiet", "-m", "must fail"], { PATH: tools });
	assert.notEqual(result.status, 0);
	assert.match(result.stderr + result.stdout, /dotnet.*ENOENT/);
	assert.equal(f.git("rev-parse", "HEAD"), beforeHead);
	assert.equal(f.git("diff", "--cached", "--binary"), beforeIndex);
});

test("real SDK formats staged C# using repository whitespace rules", t => {
	const f = fixture(t);
	cpSync(join(root, ".editorconfig"), join(f.directory, ".editorconfig"));
	cpSync(join(root, "global.json"), join(f.directory, "global.json"));
	f.write(
		"real 'C#' file.cs",
		"class Fixture\n{\n    void Run()\n    {\n        if(true)\n        {\n            return;\n        }\n    }\n}\n"
	);
	f.git("add", "--", "real 'C#' file.cs");
	const result = commit(f);
	assert.equal(result.status, 0, result.stderr + result.stdout);
	const committed = f.git("show", "HEAD:real 'C#' file.cs");
	assert.match(committed, /class Fixture \{/);
	assert.match(committed, /\tvoid Run\(\) \{/);
	assert.match(committed, /\t\tif \(true\) \{/);
	assert.ok(!committed.includes("\r"));
	assert.ok(!committed.endsWith("\n"));
	const working = f.read("real 'C#' file.cs");
	assert.match(working, /\r\n/);
	assert.equal(working.replaceAll("\r\n", "\n"), committed);
	const check = f.run(process.execPath, ["scripts/format-dotnet.mjs", "--check"]);
	assert.equal(check.status, 0, check.stderr + check.stdout);
});

test("C# formatting preserves partially staged edits with Git CRLF normalization", t => {
	const f = fixture(t);
	cpSync(join(root, ".editorconfig"), join(f.directory, ".editorconfig"));
	cpSync(join(root, "global.json"), join(f.directory, "global.json"));
	const initial = 'class Fixture {\r\n\tstring first = "base";\r\n\r\n\tstring last = "base";\r\n}';
	f.write("partial C#.cs", initial);
	f.git("add", "--", "partial C#.cs");
	const baseline = commit(f);
	assert.equal(baseline.status, 0, baseline.stderr + baseline.stdout);
	const staged = initial.replace('first = "base"', 'first="staged"');
	f.write("partial C#.cs", staged);
	f.git("add", "--", "partial C#.cs");
	f.write("partial C#.cs", staged.replace('last = "base"', 'last = "unstaged"'));
	const result = commit(f);
	assert.equal(result.status, 0, result.stderr + result.stdout);
	const committed = f.git("show", "HEAD:partial C#.cs");
	assert.match(committed, /first = "staged"/);
	assert.match(committed, /last = "base"/);
	assert.ok(!committed.includes("\r"));
	const working = f.read("partial C#.cs");
	assert.match(working, /first = "staged"/);
	assert.match(working, /last = "unstaged"/);
	assert.match(working, /\r\n/);
	assert.equal(f.git("diff", "--cached"), "");
});

test("missing hook dependencies reject a commit", t => {
	const f = fixture(t);
	rmSync(join(f.directory, "node_modules"));
	mkdirSync(join(f.directory, "node_modules"));
	f.write("missing dependency.js", "const value={value:1}\n");
	f.git("add", "--", "missing dependency.js");
	const beforeHead = f.git("rev-parse", "HEAD");
	const beforeIndex = f.git("diff", "--cached", "--binary");
	const delimiter = process.platform === "win32" ? ";" : ":";
	const path = process.env.PATH.split(delimiter)
		.filter(entry => !entry.includes("node_modules"))
		.join(delimiter);
	const result = f.run("git", ["commit", "--quiet", "-m", "must fail"], { PATH: path });
	assert.notEqual(result.status, 0);
	assert.match(result.stderr + result.stdout, /lint-staged/);
	assert.equal(f.git("rev-parse", "HEAD"), beforeHead);
	assert.equal(f.git("diff", "--cached", "--binary"), beforeIndex);
});

test("C# commit ignores long local paths without exceeding Windows arguments", t => {
	const f = fixture(t);
	cpSync(join(root, ".editorconfig"), join(f.directory, ".editorconfig"));
	cpSync(join(root, "global.json"), join(f.directory, "global.json"));
	f.write(".gitignore", "node_modules\n.husky/_/\n*.user\nlocal-*.cs\n");
	const ignored = [];
	for (let index = 0; index < 220; index++) {
		for (const extension of ["user", "cs"]) {
			const file = `local-${"long-ignored-path-".repeat(10)}${index}.${extension}`;
			const contents = Buffer.from(`class Local${index}{void Run(){}}\n`);
			f.write(file, contents);
			ignored.push([file, contents]);
		}
	}
	assert.ok(ignored.map(([file]) => file).join(" ").length > 32767);
	let overrides = {};
	if (process.platform !== "win32") {
		// Enforce the Windows ceiling while still invoking the actual SDK on Linux.
		const tools = mkdtempSync(join(tmpdir(), "skillhold-bounded-sdk-"));
		t.after(() => rmSync(tools, { recursive: true, force: true }));
		const location = spawnSync("which", ["dotnet"], { encoding: "utf8" });
		assert.equal(location.status, 0, location.stderr);
		writeFileSync(
			join(tools, "dotnet"),
			`#!/bin/sh
if [ "\${#*}" -gt 32767 ]; then
  echo "Windows command-line limit exceeded" >&2
  exit 42
fi
exec "$FORMAT_TEST_DOTNET" "$@"
`,
			{ mode: 0o755 }
		);
		overrides = { PATH: tools + ":" + process.env.PATH, FORMAT_TEST_DOTNET: location.stdout.trim() };
	}
	f.write("selected.cs", "class Selected\n{\n    void Run()\n    {\n        return;\n    }\n}\n");
	f.git("add", "--", "selected.cs");
	const result = f.run("git", ["commit", "--quiet", "-m", "bounded C# formatting"], overrides);
	assert.equal(result.status, 0, result.stderr + result.stdout);
	assert.match(f.git("show", "HEAD:selected.cs"), /class Selected \{\n\tvoid Run\(\) \{/);
	for (const [file, contents] of ignored) assert.deepEqual(readFileSync(join(f.directory, file)), contents);
});

test("C# commit preserves nested editorconfig precedence", t => {
	const f = fixture(t);
	cpSync(join(root, ".editorconfig"), join(f.directory, ".editorconfig"));
	cpSync(join(root, "global.json"), join(f.directory, "global.json"));
	mkdirSync(join(f.directory, "nested", "deeper"), { recursive: true });
	f.write(
		"nested/.editorconfig",
		"[*.cs]\nindent_style = space\nindent_size = 2\nend_of_line = lf\ncsharp_new_line_before_open_brace = all\n"
	);
	const source = "class Nested {\nvoid Run(){\nreturn;\n}\n}\n";
	f.write("nested/deeper/selected.cs", source);
	f.git("add", "--", "nested/deeper/selected.cs");
	const check = f.run(process.execPath, ["scripts/format-dotnet.mjs", "--check"]);
	assert.notEqual(check.status, 0);
	assert.equal(f.read("nested/deeper/selected.cs"), source);
	const result = commit(f);
	assert.equal(result.status, 0, result.stderr + result.stdout);
	const working = f.read("nested/deeper/selected.cs");
	assert.match(working, /class Nested\n\{\n  void Run\(\)\n  \{\n    return;/);
	assert.ok(!working.includes("\r"));
	assert.ok(!working.includes("\t"));
	const verified = f.run(process.execPath, ["scripts/format-dotnet.mjs", "--check"]);
	assert.equal(verified.status, 0, verified.stderr + verified.stdout);
});
