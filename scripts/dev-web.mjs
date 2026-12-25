import { spawn } from "node:child_process";
import { once } from "node:events";
import { setTimeout } from "node:timers/promises";
import { fileURLToPath } from "node:url";
import { developmentPorts } from "./dev-ports.mjs";

const web = fileURLToPath(new URL("../apps/web/", import.meta.url));
const ports = developmentPorts();
const readinessUrl = `http://127.0.0.1:${ports.api}/api/bootstrap`;

async function waitForServer() {
	console.log("Waiting for the API before starting the dashboard...");
	const deadline = performance.now() + 120_000;
	while (performance.now() < deadline) {
		try {
			const response = await fetch(readinessUrl, {
				signal: AbortSignal.timeout(Math.max(1, Math.min(1000, Math.ceil(deadline - performance.now())))),
				redirect: "manual"
			});
			await response.body?.cancel();
			if (response.status === 200) return true;
		} catch {
			// The server may still be building or opening its storage.
		}
		await setTimeout(Math.max(0, Math.min(250, deadline - performance.now())));
	}
	console.error("The API did not become ready within 120 seconds. Check the server output above.");
	return false;
}

async function main() {
	if (!(await waitForServer())) {
		process.exitCode = 1;
		return;
	}
	const vite = spawn(
		process.execPath,
		["node_modules/vite/bin/vite.js", "--host", "0.0.0.0", "--port", String(ports.web), "--strictPort"],
		{ cwd: web, stdio: "inherit" }
	);
	const [code] = await once(vite, "exit");
	process.exitCode = code ?? 1;
}

main().catch(() => {
	console.error("Could not start the dashboard. Check the development launcher output above.");
	process.exitCode = 1;
});
