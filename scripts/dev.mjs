import { developmentPorts } from "./dev-ports.mjs";
import { developmentStateRoot } from "./dev-state.mjs";
import { preparePackages, writeCurrentIdentity } from "./dev-packages.mjs";
import { randomBytes } from "node:crypto";
import { chmod, mkdir, readFile, writeFile } from "node:fs/promises";
import { join } from "node:path";
import { setTimeout } from "node:timers/promises";
import { fileURLToPath } from "node:url";
import concurrently from "concurrently";

const root = fileURLToPath(new URL("../", import.meta.url));
const devRoot = join(root, ".dev");

async function privateDirectory(path) {
	await mkdir(path, { recursive: true, mode: 0o700 });
	if (process.platform !== "win32") await chmod(path, 0o700);
}

async function bootstrapSecret(secretPath) {
	if (process.env.Authority__BootstrapSecret !== undefined) {
		return process.env.Authority__BootstrapSecret;
	}
	try {
		await writeFile(secretPath, randomBytes(32).toString("base64url"), {
			flag: "wx",
			mode: 0o600
		});
	} catch (error) {
		if (error.code !== "EEXIST") throw error;
	}
	if (process.platform !== "win32") await chmod(secretPath, 0o600);
	return readFile(secretPath, "utf8");
}

/** Lets the dashboard mark downloads as stale after source edits. Each refresh waits for the one before it. */
async function keepIdentityCurrent() {
	for (;;) {
		await setTimeout(3000, undefined, { ref: false });
		await writeCurrentIdentity().catch(() => console.error("Could not refresh development package source identity."));
	}
}

async function main() {
	const ports = developmentPorts();
	const stateRoot = developmentStateRoot(root);
	const dataRoot = join(stateRoot, "data");
	const secretPath = join(stateRoot, "bootstrap-secret");
	await privateDirectory(devRoot);
	await privateDirectory(stateRoot);
	await privateDirectory(dataRoot);
	const identity = await preparePackages();
	void keepIdentityCurrent();
	const secret = await bootstrapSecret(secretPath);
	if (!secret.trim() || Buffer.byteLength(secret, "utf8") < 32) {
		console.error(
			`Bootstrap secret must contain at least 32 UTF-8 bytes. Update Authority__BootstrapSecret or ${secretPath}.`
		);
		process.exitCode = 1;
		return;
	}
	const env = {
		...process.env,
		ASPNETCORE_ENVIRONMENT: "Development",
		DOTNET_ENVIRONMENT: "Development",
		Authority__BootstrapSecret: secret,
		Authority__DatabasePath: process.env.Authority__DatabasePath ?? join(dataRoot, "authority.db"),
		Library__StoreRoot: process.env.Library__StoreRoot ?? join(dataRoot, "store"),
		DevelopmentPackages__Root: join(devRoot, "packages"),
		DevelopmentPackages__PublicKeyPath: join(stateRoot, "trust/release-public-key.pem"),
		DevelopmentPackages__CurrentBuildPath: join(devRoot, "current-build.json"),
		SkillholdBuildVersion: identity.version,
		VITE_API_PROXY_TARGET: `http://127.0.0.1:${ports.api}`
	};
	console.log(`Dashboard: http://127.0.0.1:${ports.web} (LAN: http://<server-ip>:${ports.web})`);
	console.log(`API: http://127.0.0.1:${ports.api}`);
	console.log(`Shared development state: ${stateRoot}`);
	console.log(
		process.env.Authority__BootstrapSecret === undefined
			? `Setup secret file: ${secretPath}`
			: "Setup secret supplied through Authority__BootstrapSecret."
	);
	const { result } = concurrently(
		[
			{
				name: "web",
				command: "node scripts/dev-web.mjs",
				env
			},
			{
				name: "server",
				command: `dotnet run --no-restore --project apps/server/Skillhold.Server.csproj --urls http://127.0.0.1:${ports.api}`,
				env
			}
		],
		{
			cwd: root,
			prefix: "name",
			killOthersOn: ["success", "failure"],
			killTimeout: 5000,
			successCondition: "first"
		}
	);
	try {
		await result;
	} catch {
		process.exitCode = 1;
	}
}

main().catch(error => {
	console.error(error.message);
	console.error(
		"Could not prepare the development launcher. Check development directory permissions and run pnpm restore first."
	);
	process.exitCode = 1;
});
