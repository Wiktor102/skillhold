import { developmentPorts } from "./dev-ports.mjs";
import { setTimeout } from "node:timers/promises";
import { fileURLToPath } from "node:url";
import concurrently from "concurrently";

const root = fileURLToPath(new URL("../", import.meta.url));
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
	const { result } = concurrently([`pnpm --filter @skillhold/web dev --host 0.0.0.0 --port ${ports.web} --strictPort`], {
		cwd: root,
		raw: true
	});
	try {
		await result;
	} catch {
		process.exitCode = 1;
	}
}

main().catch(() => {
	console.error("Could not start the dashboard. Check the development launcher output above.");
	process.exitCode = 1;
});
