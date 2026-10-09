import { spawnSync } from "node:child_process";
import { createRequire } from "node:module";
import { dirname, join } from "node:path";
import { defineConfig } from "lint-staged/config";
import { fileBatches, formatDotnet, isFormatSource } from "./scripts/format-dotnet.mjs";

const require = createRequire(import.meta.url);

export default defineConfig({
	"*.{js,cjs,mjs,jsx,ts,cts,mts,tsx,css,scss,json,jsonc,yaml,yml,md,mdx,html}": {
		title: "Format staged web and repository files",
		task: async files => {
			const included = files.filter(isFormatSource);
			if (!included.length) return;
			const prettier = join(dirname(require.resolve("prettier/package.json")), "bin/prettier.cjs");
			for (const batch of fileBatches(included)) {
				const result = spawnSync(process.execPath, [prettier, "--write", "--", ...batch], {
					encoding: "utf8",
					shell: false
				});
				if (result.error || result.status !== 0) {
					throw new Error(result.error?.message || result.stderr || result.stdout || "Prettier failed");
				}
			}
		}
	},
	"*.cs": {
		title: "Format staged C# whitespace",
		task: async files => formatDotnet(files)
	}
});
