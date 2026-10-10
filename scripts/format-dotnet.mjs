import {
	copyFileSync,
	existsSync,
	mkdirSync,
	mkdtempSync,
	readFileSync,
	realpathSync,
	rmSync,
	writeFileSync
} from "node:fs";
import { tmpdir } from "node:os";
import { spawnSync } from "node:child_process";
import { dirname, isAbsolute, join, relative, resolve, sep } from "node:path";
import { pathToFileURL } from "node:url";

const excludedDirectory =
	/(?:^|\/)(?:\.git|node_modules|bin|obj|dist|coverage|TestResults|test-results|playwright-report|\.generated)(?:\/|$)/i;

export function isFormatSource(file) {
	const path = relative(process.cwd(), file).replaceAll("\\", "/");
	return !excludedDirectory.test(path) && !path.endsWith(".module.css.d.ts");
}

export function fileBatches(files) {
	// Leave room for executable paths and argument quoting on Windows.
	const batches = [];
	let batch = [];
	let length = 0;
	for (const file of files) {
		if (length + file.length > 6000 && batch.length) {
			batches.push(batch);
			batch = [];
			length = 0;
		}
		batch.push(file);
		length += file.length + 3;
	}
	if (batch.length) batches.push(batch);
	return batches;
}

function repositoryPath(root, file) {
	const path = relative(root, resolve(root, file));
	const actual = relative(realpathSync(root), realpathSync(resolve(root, file)));
	if (
		!path ||
		isAbsolute(path) ||
		path === ".." ||
		path.startsWith(`..${sep}`) ||
		isAbsolute(actual) ||
		actual === ".." ||
		actual.startsWith(`..${sep}`)
	) {
		throw new Error("Formatting path escapes the repository");
	}
	return path;
}

export function formatDotnet(files, check = false) {
	const root = process.cwd();
	const included = [
		...new Set(files.filter(file => isFormatSource(file) && existsSync(file)).map(file => repositoryPath(root, file)))
	];
	if (!included.length) return;
	const temporary = mkdtempSync(join(tmpdir(), "skillhold-dotnet-format-"));
	const formatted = [];
	try {
		for (const [index, batch] of fileBatches(included).entries()) {
			const folder = join(temporary, String(index));
			const configs = new Set();
			for (const file of batch) {
				const target = join(folder, file);
				mkdirSync(dirname(target), { recursive: true });
				copyFileSync(join(root, file), target);
				let ancestor = dirname(file);
				while (true) {
					const config = join(ancestor, ".editorconfig");
					if (existsSync(join(root, config))) configs.add(repositoryPath(root, config));
					if (ancestor === ".") break;
					ancestor = dirname(ancestor);
				}
			}
			for (const config of configs) copyFileSync(join(root, config), join(folder, config));
			const args = ["format", "whitespace", folder, "--folder"];
			if (check) args.push("--verify-no-changes");
			// Keep the repository cwd so global.json selects the pinned SDK.
			const result = spawnSync("dotnet", args, { cwd: root, encoding: "utf8", shell: false });
			if (result.error || result.status !== 0) {
				throw new Error(result.error?.message || result.stderr || result.stdout || "dotnet format failed");
			}
			if (!check) {
				for (const file of batch) formatted.push([file, readFileSync(join(folder, file))]);
			}
		}
		// Leave originals untouched until every formatter process has succeeded.
		for (const [file, contents] of formatted) writeFileSync(join(root, file), contents);
	} finally {
		rmSync(temporary, { recursive: true, force: true });
	}
}

if (process.argv[1] && import.meta.url === pathToFileURL(process.argv[1]).href) {
	const result = spawnSync("git", ["ls-files", "--cached", "--others", "--exclude-standard", "-z"], { encoding: "utf8" });
	if (result.error || result.status !== 0) throw new Error(result.error?.message || result.stderr);
	const files = [...new Set(result.stdout.split("\0").filter(file => file.endsWith(".cs")))];
	formatDotnet(files, process.argv.includes("--check"));
}
