import { spawnSync } from "node:child_process";
import { join } from "node:path";

export function developmentStateRoot(sourceRoot) {
	const result = spawnSync("git", ["rev-parse", "--path-format=absolute", "--git-common-dir"], {
		cwd: sourceRoot,
		encoding: "utf8"
	});
	if (result.error || result.status !== 0 || !result.stdout.trim()) {
		throw new Error("Cannot resolve shared development state. Ensure Git is installed and run from a Git checkout.", {
			cause: result.error
		});
	}
	return join(result.stdout.trim(), "skillhold-dev");
}
