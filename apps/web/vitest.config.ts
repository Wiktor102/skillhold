import react from "@vitejs/plugin-react";
import { defineConfig } from "vitest/config";

export default defineConfig({
	plugins: [react()],
	test: {
		environment: "jsdom",
		// Let jsdom provide Storage and its instances from the same browser realm.
		execArgv: ["--no-experimental-webstorage"],
		globals: true,
		setupFiles: "./src/test/setup.ts",
		css: true,
		restoreMocks: true
	}
});
