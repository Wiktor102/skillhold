import { randomBytes } from "node:crypto";
import { chmod, mkdir, readFile, writeFile } from "node:fs/promises";
import { join } from "node:path";
import { fileURLToPath } from "node:url";
import concurrently from "concurrently";

const root = fileURLToPath(new URL("../", import.meta.url));
const devRoot = join(root, ".dev");
const dataRoot = join(devRoot, "data");
const secretPath = join(devRoot, "bootstrap-secret");

async function privateDirectory(path) {
	await mkdir(path, { recursive: true, mode: 0o700 });
	if (process.platform !== "win32") await chmod(path, 0o700);
}

async function bootstrapSecret() {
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

async function main() {
	await privateDirectory(devRoot);
	await privateDirectory(dataRoot);
	const secret = await bootstrapSecret();
	if (!secret.trim() || Buffer.byteLength(secret, "utf8") < 32) {
		console.error(
			"Bootstrap secret must contain at least 32 UTF-8 bytes. Update Authority__BootstrapSecret or .dev/bootstrap-secret."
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
		Library__CanonicalRoot: process.env.Library__CanonicalRoot ?? join(dataRoot, "canonical")
	};
	console.log("Dashboard: http://127.0.0.1:5173 (LAN: http://<server-ip>:5173)");
	console.log("API: http://127.0.0.1:5050");
	console.log(
		process.env.Authority__BootstrapSecret === undefined
			? `Setup secret file: ${secretPath}`
			: "Setup secret supplied through Authority__BootstrapSecret."
	);
	const { result } = concurrently(
		[
			{
				name: "web",
				command: "pnpm --filter @skillhold/web dev --host 0.0.0.0 --port 5173 --strictPort",
				env
			},
			{ name: "server", command: "pnpm dev:server", env }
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

main().catch(() => {
	console.error("Could not prepare the development launcher. Check .dev permissions and run pnpm restore first.");
	process.exitCode = 1;
});
