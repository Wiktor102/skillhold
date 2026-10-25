import assert from "node:assert/strict";
import { spawnSync } from "node:child_process";
import { mkdtemp, mkdir, readdir, rm } from "node:fs/promises";
import { tmpdir } from "node:os";
import { isAbsolute, join } from "node:path";
import test from "node:test";

// A parent launched by Git may carry GIT_DIR/GIT_WORK_TREE or config overrides.
// Every fixture child must discover only its own synthetic repository.
const env = Object.fromEntries(Object.entries(process.env).filter(([key]) => !key.startsWith("GIT_")));
const helperUrl = new URL("../dev-state.mjs", import.meta.url).href;

function git(cwd, ...args) {
	const result = spawnSync("git", args, { cwd, env, encoding: "utf8" });
	assert.equal(result.status, 0, result.stderr || result.error?.message);
}

function resolveState(cwd) {
	return spawnSync(
		process.execPath,
		[
			"--input-type=module",
			"--eval",
			`import { developmentStateRoot } from ${JSON.stringify(helperUrl)}; console.log(developmentStateRoot(process.cwd()));`
		],
		{ cwd, env, encoding: "utf8" }
	);
}

function stateRoot(cwd) {
	const result = resolveState(cwd);
	assert.equal(result.status, 0, result.stderr || result.error?.message);
	return result.stdout.trim();
}

async function fixture(action) {
	const directory = await mkdtemp(join(tmpdir(), "skillhold dev state "));
	try {
		await action(directory);
	} finally {
		await rm(directory, { recursive: true, force: true });
	}
}

test("root and linked worktree share one absolute state root, independent clones do not", () =>
	fixture(async directory => {
		const root = join(directory, "source checkout");
		const linked = join(directory, "linked checkout");
		const clone = join(directory, "independent clone");
		git(directory, "init", root);
		git(
			root,
			"-c",
			"user.name=Synthetic Fixture",
			"-c",
			"user.email=fixture@example.invalid",
			"commit",
			"--allow-empty",
			"-m",
			"Synthetic fixture"
		);
		git(root, "worktree", "add", "-b", "synthetic-linked", linked);
		git(directory, "clone", "--no-hardlinks", root, clone);

		const expected = join(root, ".git", "skillhold-dev");
		assert.equal(stateRoot(root), expected);
		assert.ok(isAbsolute(stateRoot(linked)));
		assert.equal(stateRoot(linked), expected);
		assert.equal(stateRoot(clone), join(clone, ".git", "skillhold-dev"));
		assert.notEqual(stateRoot(clone), expected);
		assert.ok(!(await readdir(join(root, ".git"))).includes("skillhold-dev"));
	}));

test("outside Git fails actionably without creating independent state", () =>
	fixture(async directory => {
		const outside = join(directory, "outside checkout");
		await mkdir(outside);
		const result = resolveState(outside);
		assert.notEqual(result.status, 0);
		assert.match(result.stderr, /Cannot resolve shared development state/);
		assert.match(result.stderr, /Git is installed.*Git checkout/);
		assert.equal(result.stdout, "");
		assert.deepEqual(await readdir(outside), []);
	}));
