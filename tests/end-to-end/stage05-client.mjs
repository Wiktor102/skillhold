import { spawn } from "node:child_process";
import { once } from "node:events";
import * as fs from "node:fs";
import { basename, delimiter, join, resolve } from "node:path";
import { setTimeout as delay } from "node:timers/promises";
import { fileURLToPath } from "node:url";
import { parseArgs } from "node:util";

const usage = "Usage: node tests/end-to-end/stage05-client.mjs FIXTURE_ROOT A|B start|stop|restart";
let args;
try {
	args = parseArgs({ options: { help: { type: "boolean", short: "h" } }, allowPositionals: true });
} catch {
	console.error(usage);
	process.exit(2);
}
if (args.values.help) {
	console.log(usage);
	process.exit(0);
}
const [fixtureRoot, label, action] = args.positionals;
if (args.positionals.length !== 3 || !["A", "B"].includes(label) || !["start", "stop", "restart"].includes(action)) {
	console.error(usage);
	process.exit(2);
}

const root = fs.realpathSync.native(fixtureRoot || ".");
const metadata = join(root, "runtime.json");
const contents = fs.readFileSync(metadata, "utf8");
let runtime;
try {
	runtime = JSON.parse(contents);
} catch {
	throw new Error("Invalid fixture runtime.json");
}
const device = runtime.devices.find(item => item.label === label);
if (!device) throw new Error(`Fixture client ${label} is missing from runtime.json`);
const config = join(root, label, "config");
const repo = fileURLToPath(new URL("../../", import.meta.url));

function running() {
	if (!Number.isSafeInteger(device.pid) || device.pid <= 0) return false;
	try {
		const command = fs.readFileSync(`/proc/${device.pid}/cmdline`, "utf8").split("\0");
		return (
			command.some(arg => basename(arg) === "Skillhold.Agent.dll") &&
			command.some((arg, index) => arg === "--config-root" && command[index + 1] === config)
		);
	} catch (error) {
		if (error.code === "ENOENT") return false;
		throw error;
	}
}

function dotnetHost() {
	if (process.env.DOTNET_HOST_PATH) return process.env.DOTNET_HOST_PATH;
	for (const directory of (process.env.PATH ?? "/bin:/usr/bin").split(delimiter)) {
		const candidate = resolve(directory, "dotnet");
		try {
			fs.accessSync(candidate, fs.constants.X_OK);
			if (fs.statSync(candidate).isFile()) return candidate;
		} catch {
			// Continue searching PATH for an executable host.
		}
	}
	return "/root/.local/share/dotnet-10/dotnet";
}

if (action !== "start" && running()) {
	process.kill(device.pid, "SIGTERM");
	for (let attempt = 0; attempt < 50 && running(); attempt++) await delay(100);
	if (running()) throw new Error("Client did not stop; no new instance was started");
}

if (action !== "stop") {
	if (running()) throw new Error("Client is already running");
	const log = fs.openSync(join(root, `agent-${label}.log`), "a", 0o600);
	let child;
	try {
		child = spawn(
			dotnetHost(),
			[
				join(repo, "apps/agent/bin/Release/net10.0/Skillhold.Agent.dll"),
				"run",
				"--config-root",
				config,
				"--data-root",
				device.data
			],
			{
				cwd: repo,
				env: { ...process.env, SKILLHOLD_TARGET_HOME: device.home },
				stdio: ["ignore", log, log],
				detached: true
			}
		);
		await once(child, "spawn");
		child.unref();
	} finally {
		fs.closeSync(log);
	}
	device.pid = child.pid;
	fs.chmodSync(metadata, 0o600);
	fs.writeFileSync(metadata, JSON.stringify(runtime), { mode: 0o600 });
	await delay(500);
	if (child.exitCode !== null || child.signalCode !== null) {
		throw new Error("Client exited during startup; inspect owner-only agent log");
	}
}

console.log(`Fixture client ${label} ${action} completed`);
