import { createHash, generateKeyPairSync } from "node:crypto";
import { spawnSync } from "node:child_process";
import { chmod, cp, mkdir, mkdtemp, readFile, readdir, rename, rm, stat, writeFile } from "node:fs/promises";
import { tmpdir } from "node:os";
import { join, relative } from "node:path";
import { fileURLToPath } from "node:url";
import { reserveWindowsDevelopmentSequence } from "./windows-development-sequence.mjs";
import { developmentStateRoot } from "./dev-state.mjs";

export const root = fileURLToPath(new URL("../", import.meta.url));
const excluded = new Set([
	"bin",
	"obj",
	"node_modules",
	".git",
	".dev",
	"dist",
	"packages.release.lock.json",
	"__pycache__",
	"openapi"
]);
const hash = bytes => createHash("sha256").update(bytes).digest("hex");
function command(program, args, cwd) {
	const result = spawnSync(program, args, { cwd, stdio: "inherit" });
	if (result.error || result.status !== 0)
		throw new Error(`${program} failed. Restore dependencies and check the build output.`);
}
function releaseTool(args, sourceRoot = root) {
	const project = join(sourceRoot, "apps/release-tool/Skillhold.ReleaseTool.csproj");
	const result = spawnSync(
		"dotnet",
		["run", "--project", project, "-c", "Release", "--no-restore", "--verbosity", "quiet", "--", ...args],
		{ cwd: sourceRoot, encoding: "utf8", stdio: ["ignore", "pipe", "inherit"] }
	);
	if (result.error || result.status !== 0) throw new Error("Development package validation or signing failed.");
	return result.stdout;
}
export function packageIdentityMatches(packaged, current) {
	return ["version", "sourceCommit", "dirty", "inputFingerprint"].every(field => packaged[field] === current[field]);
}
export function supportedPlatform(platform = process.platform, architecture = process.arch) {
	if (architecture !== "x64" || !["linux", "win32"].includes(platform))
		throw new Error("Development companions support Linux x64 and Windows x64 hosts only.");
	return platform === "win32" ? "windows" : "linux";
}

export async function windowsPackageArguments({ sourceRoot, version, environment = process.env }) {
	const directory = developmentStateRoot(sourceRoot);
	const configPath = join(directory, "windows-packaging.json");
	let config;
	try {
		config = JSON.parse((await readFile(configPath, "utf8")).replace(/^\uFEFF/, ""));
	} catch (error) {
		if (error instanceof SyntaxError) throw new Error("Invalid JSON in local windows-packaging.json.");
		if (error.code !== "ENOENT") throw error;
	}
	const publisher = environment.SKILLHOLD_WINDOWS_PUBLISHER || (config?.publisher ?? "CN=Skillhold Development");
	const thumbprint = environment.SKILLHOLD_WINDOWS_CERTIFICATE_THUMBPRINT || config?.certificateThumbprint;
	if (
		typeof publisher !== "string" ||
		!publisher.startsWith("CN=") ||
		!/development/i.test(publisher) ||
		publisher !== publisher.trim()
	)
		throw new Error("Native development packages require a certificate publisher containing Development.");
	if (typeof thumbprint !== "string" || !/^[a-fA-F0-9]{40}$/.test(thumbprint))
		throw new Error(
			"Set certificateThumbprint in local windows-packaging.json to the SHA-1 thumbprint of the development signer in CurrentUser/My. See install/windows/README.md."
		);

	const worktrees = spawnSync("git", ["worktree", "list", "--porcelain", "-z"], { cwd: sourceRoot, encoding: "utf8" });
	if (worktrees.error || worktrees.status !== 0)
		throw new Error("Cannot list worktrees to check existing Windows reservations.");
	const legacyDirectories = worktrees.stdout
		.split("\0")
		.filter(field => field.startsWith("worktree "))
		.map(field => join(field.slice("worktree ".length), ".dev"));
	const sequence = await reserveWindowsDevelopmentSequence({
		directory,
		legacyDirectories,
		publisher,
		version,
		sequence: environment.SKILLHOLD_WINDOWS_DEVELOPMENT_SEQUENCE || undefined
	});
	const args = [
		"--windows-publisher",
		publisher,
		"--windows-certificate-thumbprint",
		thumbprint,
		"--windows-development-sequence",
		String(sequence)
	];
	if (environment.SKILLHOLD_WINDOWS_RELEASE_ORIGIN)
		args.push("--windows-release-origin", environment.SKILLHOLD_WINDOWS_RELEASE_ORIGIN);
	return args;
}
export async function sourceIdentity(sourceRoot = root) {
	const inputs = [];
	async function visit(path) {
		for (const entry of await readdir(path, { withFileTypes: true })) {
			if (excluded.has(entry.name)) continue;
			const full = join(path, entry.name);
			if (entry.isDirectory()) await visit(full);
			else if (entry.isFile()) inputs.push(full);
			else throw new Error("Package inputs cannot contain symbolic links.");
		}
	}
	for (const name of [
		"scripts",
		"install",
		"packages/contracts",
		"packages/sync-core",
		"packages/agent-adapters",
		"packages/release-trust",
		"packages/notifications",
		"apps/agent",
		"apps/updater",
		"apps/tray-windows",
		"apps/release-tool"
	]) {
		try {
			await visit(join(sourceRoot, name));
		} catch (error) {
			if (error.code !== "ENOENT") throw error;
		}
	}
	for (const entry of await readdir(sourceRoot))
		if (
			entry === "VERSION" ||
			/\.(props|targets|sln)$/.test(entry) ||
			["LICENSE", "global.json", "NuGet.Config", "nuget.config", "pnpm-lock.yaml"].includes(entry)
		)
			inputs.push(join(sourceRoot, entry));
	try {
		const icon = join(sourceRoot, "apps/web/public/apple-touch-icon.png");
		if ((await stat(icon)).isFile()) inputs.push(icon);
	} catch (error) {
		if (error.code !== "ENOENT") throw error;
	}
	const fingerprint = createHash("sha256");
	const relativeInput = path => relative(sourceRoot, path).replaceAll("\\", "/");
	for (const path of inputs.sort((left, right) =>
		relativeInput(left) < relativeInput(right) ? -1 : relativeInput(left) > relativeInput(right) ? 1 : 0
	)) {
		fingerprint.update(relativeInput(path));
		fingerprint.update("\0");
		fingerprint.update(await readFile(path));
		fingerprint.update("\0");
	}
	const git = args => {
		const result = spawnSync("git", args, { cwd: sourceRoot, encoding: "utf8" });
		if (result.status !== 0) throw new Error("Cannot identify the development checkout.");
		return result.stdout.trim();
	};
	const sourceCommit = git(["rev-parse", "HEAD"]);
	const dirty = git(["status", "--porcelain"]).length > 0;
	const base = (await readFile(join(sourceRoot, "VERSION"), "utf8")).trim();
	if (!/^\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?$/.test(base)) throw new Error("VERSION must contain a supported SemVer value.");
	return {
		version: `${base.replace(/-.*/, "")}-dev.${sourceCommit.slice(0, 12)}${dirty ? ".dirty" : ""}`,
		sourceCommit,
		dirty,
		inputFingerprint: fingerprint.digest("hex")
	};
}
export async function writeCurrentIdentity(sourceRoot = root) {
	const identity = await sourceIdentity(sourceRoot);
	const directory = join(sourceRoot, ".dev");
	await mkdir(directory, { recursive: true });
	const temporary = join(directory, `current-${process.pid}.tmp`);
	await writeFile(temporary, JSON.stringify(identity) + "\n");
	await rename(temporary, join(directory, "current-build.json"));
	return identity;
}
export async function validatePackages(directory, pinnedKey, platform, sourceRoot = root) {
	const trustDirectory = await mkdtemp(join(tmpdir(), "skillhold-dev-trust-"));
	try {
		const pinnedKeyPath = join(trustDirectory, "release-public-key.pem");
		await writeFile(pinnedKeyPath, pinnedKey, { mode: 0o600 });
		const { build, manifest } = JSON.parse(releaseTool(["verify-development", directory, pinnedKeyPath], sourceRoot));
		if (!manifest.artifacts.some(artifact => artifact.platform === platform))
			throw new Error("Development host package is missing.");
		return { ...build, version: manifest.version, manifest };
	} finally {
		await rm(trustDirectory, { recursive: true, force: true });
	}
}
export function validateWindowsBundle(archive, identity, publicKeyPath, sourceRoot = root) {
	command(
		process.platform === "win32" ? "python" : "python3",
		[
			"scripts/import-windows.py",
			"--archive",
			archive,
			"--version",
			identity.version,
			"--source-commit",
			identity.sourceCommit,
			"--input-fingerprint",
			identity.inputFingerprint,
			...(publicKeyPath ? ["--public-key", publicKeyPath] : [])
		],
		sourceRoot
	);
}
async function trust(sourceRoot) {
	const stateRoot = developmentStateRoot(sourceRoot);
	await mkdir(stateRoot, { recursive: true, mode: 0o700 });
	if (process.platform !== "win32") await chmod(stateRoot, 0o700);
	const directory = join(stateRoot, "trust");
	await mkdir(directory, { recursive: true, mode: 0o700 });
	if (process.platform !== "win32") await chmod(directory, 0o700);
	const privatePath = join(directory, "release-private-key.pem"),
		publicPath = join(directory, "release-public-key.pem");
	try {
		await stat(privatePath);
		await stat(publicPath);
	} catch (error) {
		if (error.code !== "ENOENT") throw error;
		const keys = generateKeyPairSync("rsa", {
			modulusLength: 3072,
			publicKeyEncoding: { type: "spki", format: "pem" },
			privateKeyEncoding: { type: "pkcs8", format: "pem" }
		});
		await writeFile(privatePath, keys.privateKey, { mode: 0o600 });
		await writeFile(publicPath, keys.publicKey, { mode: 0o600 });
	}
	if (process.platform !== "win32") await chmod(privatePath, 0o600);
	return { privatePath, publicPath, publicKey: await readFile(publicPath, "utf8") };
}
export async function preparePackages({ sourceRoot = root, refresh = false, importWindows } = {}) {
	const platform = supportedPlatform();
	const dev = join(sourceRoot, ".dev");
	await mkdir(dev, { recursive: true, mode: 0o700 });
	const lock = join(dev, "packages.lock");
	try {
		await mkdir(lock);
	} catch (error) {
		if (error.code === "EEXIST")
			throw new Error(
				"Another package build is active. If it was interrupted, remove .dev/packages.lock before retrying."
			);
		throw error;
	}
	const stage = join(dev, `packages-staging-${process.pid}`),
		destination = join(dev, "packages"),
		previous = join(dev, `packages-previous-${process.pid}`);
	try {
		const keys = await trust(sourceRoot);
		const identity = await writeCurrentIdentity(sourceRoot);
		if (!refresh) {
			try {
				const cached = await validatePackages(destination, keys.publicKey, platform, sourceRoot);
				console.log(
					packageIdentityMatches(cached, identity)
						? "Reusing validated development companions."
						: "Reusing stale development companions. Run pnpm dev:packages to refresh downloads."
				);
				return identity;
			} catch {
				console.log("Preparing missing or invalid development companions.");
			}
		}
		const windowsArguments =
			platform === "windows" ? await windowsPackageArguments({ sourceRoot, version: identity.version }) : [];
		await mkdir(join(stage, "assets"), { recursive: true });
		command(
			process.platform === "win32" ? "python" : "python3",
			[
				"scripts/package-release.py",
				"--platform",
				platform,
				"--output",
				join(stage, "assets"),
				"--public-key",
				keys.publicPath,
				"--private-key",
				keys.privatePath,
				"--development",
				"--client-only",
				"--version",
				identity.version,
				"--source-commit",
				identity.sourceCommit,
				"--input-fingerprint",
				identity.inputFingerprint,
				...windowsArguments
			],
			sourceRoot
		);
		const installerFiles = platform === "linux" ? ["install.sh"] : [];
		if (importWindows) {
			if (platform !== "linux") throw new Error("Import Windows packages on the Linux development host.");
			const importedKey = await readFile(join(importWindows, "assets/release-public-key.pem"), "utf8");
			const imported = await validatePackages(importWindows, importedKey, "windows", sourceRoot);
			if (
				imported.version !== identity.version ||
				imported.sourceCommit !== identity.sourceCommit ||
				imported.inputFingerprint !== identity.inputFingerprint
			)
				throw new Error(
					"Imported Windows packages must match the current checkout version, commit and input fingerprint."
				);
			const windows = imported.manifest.artifacts.find(item => item.platform === "windows");
			const archive = join(stage, "assets", windows.fileName);
			await cp(join(importWindows, "assets", windows.fileName), archive);
			validateWindowsBundle(archive, identity, keys.publicPath, sourceRoot);
			const bytes = await readFile(archive);
			const manifest = JSON.parse(await readFile(join(stage, "assets/release.json"), "utf8"));
			manifest.artifacts.push({ ...windows, sha256: hash(bytes), sizeBytes: bytes.length });
			await writeFile(join(stage, "assets/release.json"), JSON.stringify(manifest, null, 2) + "\n");
			releaseTool(
				["sign", join(stage, "assets/release.json"), keys.privatePath, join(stage, "assets/release.sig")],
				sourceRoot
			);
		}
		const installers = [];
		for (const fileName of installerFiles) {
			const bytes = await readFile(join(stage, "assets", fileName));
			installers.push({ fileName, sha256: hash(bytes), sizeBytes: bytes.length });
		}
		const catalog = {
			schemaVersion: 2,
			sourceCommit: identity.sourceCommit,
			dirty: identity.dirty,
			inputFingerprint: identity.inputFingerprint,
			installers
		};
		await writeFile(join(stage, "catalog.json"), JSON.stringify(catalog) + "\n");
		await writeCurrentIdentity(sourceRoot);
		await validatePackages(stage, keys.publicKey, platform, sourceRoot);
		try {
			await rename(destination, previous);
		} catch (error) {
			if (error.code !== "ENOENT") throw error;
		}
		try {
			await rename(stage, destination);
		} catch (error) {
			try {
				await rename(previous, destination);
			} catch {}
			throw error;
		}
		await rm(previous, { recursive: true, force: true });
		console.log(`Development ${platform} x64 companions are ready. Native Windows packages require a Windows host.`);
		return identity;
	} finally {
		await rm(stage, { recursive: true, force: true });
		await rm(lock, { recursive: true, force: true });
	}
}
if (process.argv[1] && fileURLToPath(import.meta.url) === process.argv[1])
	preparePackages({
		refresh: true,
		importWindows: process.argv.includes("--import-windows")
			? process.argv[process.argv.indexOf("--import-windows") + 1]
			: undefined
	}).catch(error => {
		console.error(error.message);
		process.exitCode = 1;
	});
