import { spawn } from "node:child_process";
import { once } from "node:events";
import { readFileSync } from "node:fs";
import { chmod, open, readFile, realpath, writeFile } from "node:fs/promises";
import { basename, join } from "node:path";
import { setTimeout as delay } from "node:timers/promises";

export async function controlClient(fixtureRoot, label, action) {
	const root = await realpath(fixtureRoot);
	const config = join(root, label, "config");
	const metadata = join(root, "runtime.json");
	const contents = await readFile(metadata, "utf8");
	let runtime;
	try {
		runtime = JSON.parse(contents);
	} catch {
		// JSON syntax errors can include fixture credentials.
		throw new Error("Invalid fixture runtime.json");
	}
	const device = runtime.devices.find(item => item.label === label);
	if (!device) throw new Error(`Fixture client ${label} is missing from runtime.json`);

	function running() {
		if (!Number.isSafeInteger(device.pid) || device.pid <= 0) return false;
		try {
			const args = readFileSync(`/proc/${device.pid}/cmdline`, "utf8").split("\0");
			return (
				args.some(arg => basename(arg) === "Skillhold.Agent.dll") &&
				args.some((arg, i) => arg === "--config-root" && args[i + 1] === config)
			);
		} catch (error) {
			if (error.code === "ENOENT") return false;
			throw error;
		}
	}

	if (running()) {
		if (action === "start") throw new Error("Client is already running");
		process.kill(device.pid, "SIGTERM");
		for (let i = 0; i < 50 && running(); i++) await delay(100);
		if (running()) throw new Error("Client did not stop; no new instance was started");
	}

	if (action === "stop") return;
	const repo = join(import.meta.dirname, "../..");
	const agent = join(repo, "apps/agent/bin/Release/net10.0/Skillhold.Agent.dll");
	const args = [agent, "run", "--config-root", config, "--data-root", device.data];
	await using log = await open(join(root, `agent-${label}.log`), "a", 0o600);
	const PATH = `${process.env.PATH ?? "/bin:/usr/bin"}:/root/.local/share/dotnet-10`;
	const child = spawn(process.env.DOTNET_HOST_PATH || "dotnet", args, {
		cwd: repo,
		env: { ...process.env, PATH, SKILLHOLD_TARGET_HOME: device.home },
		stdio: ["ignore", log.fd, log.fd],
		detached: true
	});
	await once(child, "spawn");
	child.unref();
	device.pid = child.pid;
	await chmod(metadata, 0o600);
	await writeFile(metadata, JSON.stringify(runtime), { mode: 0o600 });
	await delay(500);
	if (child.exitCode !== null || child.signalCode !== null) {
		throw new Error("Client exited during startup; inspect owner-only agent log");
	}
}

if (import.meta.main) {
	const [fixtureRoot, label, action, extra] = process.argv.slice(2);
	const usage = "Usage: node tests/end-to-end/two-device-client.mjs FIXTURE_ROOT A|B start|stop|restart";
	if (["-h", "--help"].includes(fixtureRoot)) {
		console.log(usage);
		process.exit(0);
	}
	if (!["A", "B"].includes(label) || !["start", "stop", "restart"].includes(action) || extra !== undefined) {
		console.error(usage);
		process.exit(2);
	}

	await controlClient(fixtureRoot, label, action);
	console.log(`Fixture client ${label} ${action} completed`);
}
