import { createHash, generateKeyPairSync } from "node:crypto";
import { spawnSync } from "node:child_process";
import { chmod, cp, lstat, mkdir, mkdtemp, readFile, readdir, rename, rm, stat, writeFile } from "node:fs/promises";
import { tmpdir } from "node:os";
import { join, relative } from "node:path";
import { fileURLToPath } from "node:url";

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
function command(program, args, cwd, failure = `${program} failed. Restore dependencies and check the build output.`) {
	const result = spawnSync(program, args, { cwd, stdio: "inherit" });
	if (result.error || result.status !== 0) throw new Error(failure);
}
const builtReleaseTools = new Set();
function releaseTool(args, sourceRoot = root) {
	if (!builtReleaseTools.has(sourceRoot)) {
		command(
			"dotnet",
			["build", "apps/release-tool/Skillhold.ReleaseTool.csproj", "-c", "Release", "--no-restore"],
			sourceRoot
		);
		builtReleaseTools.add(sourceRoot);
	}
	command(
		"dotnet",
		[join(sourceRoot, "apps/release-tool/bin/Release/net10.0/Skillhold.ReleaseTool.dll"), ...args],
		sourceRoot,
		"Development release signature or manifest validation failed."
	);
}
export function packageIdentityMatches(packaged, current) {
	return ["version", "sourceCommit", "dirty", "inputFingerprint"].every(field => packaged[field] === current[field]);
}
export function supportedPlatform(platform = process.platform, architecture = process.arch) {
	if (architecture !== "x64" || !["linux", "win32"].includes(platform))
		throw new Error("Development companions support Linux x64 and Windows x64 hosts only.");
	return platform === "win32" ? "windows" : "linux";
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
			["global.json", "NuGet.Config", "nuget.config", "pnpm-lock.yaml"].includes(entry)
		)
			inputs.push(join(sourceRoot, entry));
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
	const catalogBytes = await readFile(join(directory, "catalog.json"));
	if (catalogBytes.length > 32768) throw new Error("Development package catalog is too large.");
	const catalog = JSON.parse(catalogBytes);
	if (
		catalog.schemaVersion !== 1 ||
		!Array.isArray(catalog.assets) ||
		catalog.assets.length > 8 ||
		!catalog.platforms.some(item => item.platform === platform && item.architecture === "x64")
	)
		throw new Error("Development package catalog is invalid.");
	const assets = join(directory, "assets");
	const intended = new Set([
		"release.json",
		"release.sig",
		"release-public-key.pem",
		...catalog.platforms.flatMap(item => [item.installerFileName, item.artifactFileName])
	]);
	if (
		new Set(catalog.assets.map(item => item.fileName)).size !== catalog.assets.length ||
		catalog.assets.some(item => !intended.has(item.fileName))
	)
		throw new Error("Catalog contains unexpected assets.");
	for (const asset of catalog.assets) {
		if (
			!/^[A-Za-z0-9][A-Za-z0-9._-]{0,180}$/.test(asset.fileName) ||
			asset.fileName.includes("..") ||
			!/^[a-f0-9]{64}$/.test(asset.sha256)
		)
			throw new Error("Unsafe package metadata.");
		if (!(await lstat(join(assets, asset.fileName))).isFile()) throw new Error("Package asset must be a regular file.");
		const bytes = await readFile(join(assets, asset.fileName));
		if (bytes.length !== asset.sizeBytes || hash(bytes) !== asset.sha256)
			throw new Error("Development package asset was modified.");
	}
	const manifestBytes = await readFile(join(assets, "release.json"));
	if (manifestBytes.length > 65536) throw new Error("Development manifest is too large.");
	if ((await readFile(join(assets, "release-public-key.pem"), "utf8")).trim() !== pinnedKey.trim())
		throw new Error("Development trust key differs.");
	const trustDirectory = await mkdtemp(join(tmpdir(), "skillhold-dev-trust-"));
	try {
		const pinnedKeyPath = join(trustDirectory, "release-public-key.pem");
		const manifestPath = join(trustDirectory, "release.json");
		const signaturePath = join(trustDirectory, "release.sig");
		await writeFile(pinnedKeyPath, pinnedKey, { mode: 0o600 });
		await writeFile(manifestPath, manifestBytes);
		await writeFile(signaturePath, await readFile(join(assets, "release.sig")));
		releaseTool(["verify", manifestPath, signaturePath, pinnedKeyPath, "--development"], sourceRoot);
	} finally {
		await rm(trustDirectory, { recursive: true, force: true });
	}
	const manifest = JSON.parse(manifestBytes);
	if (manifest.trust !== "development" || manifest.version !== catalog.version)
		throw new Error("Development manifest identity is invalid.");
	for (const item of catalog.platforms) {
		const artifact = manifest.artifacts.find(
			entry =>
				entry.component === "client" &&
				entry.platform === item.platform &&
				entry.architecture === item.architecture &&
				entry.fileName === item.artifactFileName
		);
		if (
			!artifact ||
			!catalog.assets.some(entry => entry.fileName === item.installerFileName) ||
			!catalog.assets.some(
				entry =>
					entry.fileName === artifact.fileName &&
					entry.sha256 === artifact.sha256 &&
					entry.sizeBytes === artifact.sizeBytes
			)
		)
			throw new Error("Platform package is incomplete.");
	}
	return catalog;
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
	const directory = join(sourceRoot, ".dev/trust");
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
				identity.inputFingerprint
			],
			sourceRoot
		);
		const manifest = JSON.parse(await readFile(join(stage, "assets/release.json"), "utf8"));
		const artifact = manifest.artifacts.find(item => item.component === "client" && item.platform === platform);
		const platforms = [
			{
				platform,
				architecture: "x64",
				installerFileName: platform === "linux" ? "install.sh" : "install.ps1",
				artifactFileName: artifact.fileName
			}
		];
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
			const windows = imported.platforms.find(item => item.platform === "windows");
			const archive = join(stage, "assets", windows.artifactFileName);
			await cp(join(importWindows, "assets", windows.artifactFileName), archive);
			validateWindowsBundle(archive, identity, keys.publicPath, sourceRoot);
			const installer = (await readFile(join(importWindows, "assets/install.ps1"), "utf8")).replaceAll("\r\n", "\n");
			if (!installer.includes(importedKey.replaceAll("\r\n", "\n").trim()))
				throw new Error("Windows installer does not embed its imported trust key.");
			await writeFile(
				join(stage, "assets/install.ps1"),
				installer.replace(importedKey.replaceAll("\r\n", "\n").trim(), keys.publicKey.trim())
			);
			const windowsManifest = JSON.parse(await readFile(join(importWindows, "assets/release.json"), "utf8"));
			const importedArtifact = windowsManifest.artifacts.find(item => item.fileName === windows.artifactFileName);
			const bytes = await readFile(archive);
			manifest.artifacts.push({ ...importedArtifact, sha256: hash(bytes), sizeBytes: bytes.length });
			platforms.push(windows);
			const manifestBytes = Buffer.from(JSON.stringify(manifest, null, 2) + "\n");
			await writeFile(join(stage, "assets/release.json"), manifestBytes);
			releaseTool(
				["sign", join(stage, "assets/release.json"), keys.privatePath, join(stage, "assets/release.sig")],
				sourceRoot
			);
		}
		const assets = [];
		for (const fileName of (await readdir(join(stage, "assets"))).sort()) {
			const bytes = await readFile(join(stage, "assets", fileName));
			assets.push({ fileName, sha256: hash(bytes), sizeBytes: bytes.length });
		}
		const catalog = {
			schemaVersion: 1,
			...identity,
			builtAt: new Date().toISOString(),
			platforms,
			assets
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
