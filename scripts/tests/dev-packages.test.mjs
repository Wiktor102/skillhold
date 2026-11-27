import { developmentPorts } from "../dev-ports.mjs";
import assert from "node:assert/strict";
import { constants, createHash, generateKeyPairSync, sign } from "node:crypto";
import { execFileSync } from "node:child_process";
import { mkdtemp, mkdir, writeFile, rm } from "node:fs/promises";
import { tmpdir } from "node:os";
import { join } from "node:path";
import test from "node:test";
import { developmentStateRoot } from "../dev-state.mjs";
import {
	packageIdentityMatches,
	sourceIdentity,
	supportedPlatform,
	validatePackages,
	windowsPackageArguments
} from "../dev-packages.mjs";

test("successive dirty source edits change fingerprint; ignored output and web do not", async () => {
	const root = await mkdtemp(join(tmpdir(), "skillhold-dev-inputs-"));
	try {
		execFileSync("git", ["init", "-q"], { cwd: root });
		await writeFile(join(root, "VERSION"), "0.7.0\n");
		await mkdir(join(root, "apps/agent"), { recursive: true });
		await writeFile(join(root, "apps/agent/Program.cs"), "first");
		execFileSync("git", ["add", "."], { cwd: root });
		execFileSync("git", ["-c", "user.name=Test", "-c", "user.email=test@example.invalid", "commit", "-qm", "fixture"], {
			cwd: root
		});
		await writeFile(join(root, "apps/agent/Program.cs"), "second");
		const second = await sourceIdentity(root);
		await writeFile(join(root, "apps/agent/Program.cs"), "third");
		const third = await sourceIdentity(root);
		assert.equal(second.dirty, true);
		assert.equal(third.dirty, true);
		assert.equal(second.version, third.version);
		assert.notEqual(second.inputFingerprint, third.inputFingerprint);
		await mkdir(join(root, "apps/agent/bin"));
		await writeFile(join(root, "apps/agent/bin/ignored"), "output");
		await mkdir(join(root, "apps/web"));
		await writeFile(join(root, "apps/web/ignored"), "web");
		assert.equal((await sourceIdentity(root)).inputFingerprint, third.inputFingerprint);
	} finally {
		await rm(root, { recursive: true, force: true });
	}
});

test("committing already packaged dirty bytes makes the cached identity stale", () => {
	const packaged = {
		version: "0.7.0-dev.abc.dirty",
		sourceCommit: "a".repeat(40),
		dirty: true,
		inputFingerprint: "b".repeat(64)
	};
	assert.equal(packageIdentityMatches(packaged, { ...packaged }), true);
	for (const field of ["version", "sourceCommit", "dirty", "inputFingerprint"]) {
		assert.equal(
			packageIdentityMatches(packaged, { ...packaged, [field]: field === "dirty" ? false : "changed" }),
			false
		);
	}
	const committed = { ...packaged, version: "0.7.0-dev.def", sourceCommit: "c".repeat(40), dirty: false };
	assert.equal(packageIdentityMatches(packaged, committed), false);
});

test("platform selection refuses native Windows claims on Linux and unsupported CPUs", () => {
	assert.equal(supportedPlatform("linux", "x64"), "linux");
	assert.equal(supportedPlatform("win32", "x64"), "windows");
	assert.throws(() => supportedPlatform("linux", "arm64"));
	assert.throws(() => supportedPlatform("darwin", "x64"));
	const result = (() => {
		try {
			execFileSync(
				"python3",
				[
					"scripts/package-release.py",
					"--platform",
					"windows",
					"--output",
					"/unused",
					"--public-key",
					"/unused",
					"--private-key",
					"/unused"
				],
				{ stdio: "pipe" }
			);
			return "";
		} catch (error) {
			return error.stderr.toString();
		}
	})();
	if (process.platform !== "win32") assert.match(result, /must be built on Windows/);
});

test("cached packages require pinned signature, complete platform assets and untampered bytes", async () => {
	const root = await mkdtemp(join(tmpdir(), "skillhold-dev-cache-"));
	const keys = generateKeyPairSync("rsa", {
		modulusLength: 3072,
		publicKeyEncoding: { type: "spki", format: "pem" },
		privateKeyEncoding: { type: "pkcs8", format: "pem" }
	});
	try {
		await mkdir(join(root, "assets"));
		const artifact = Buffer.from("synthetic companion");
		const digest = bytes => createHash("sha256").update(bytes).digest("hex");
		const manifest = Buffer.from(
			JSON.stringify({
				schemaVersion: 1,
				version: "0.7.0-dev.abc.dirty",
				trust: "development",
				publishedAt: "2026-01-01T00:00:00Z",
				protocol: { minimum: 1, maximum: 1 },
				artifacts: [
					{
						component: "client",
						platform: "linux",
						architecture: "x64",
						fileName: "client.tar.gz",
						sha256: digest(artifact),
						sizeBytes: artifact.length
					}
				]
			})
		);
		const files = {
			"client.tar.gz": artifact,
			"install.sh": Buffer.from("synthetic installer"),
			"release.json": manifest,
			"release.sig": Buffer.from(
				sign("sha256", manifest, {
					key: keys.privateKey,
					padding: constants.RSA_PKCS1_PSS_PADDING,
					saltLength: 32
				}).toString("base64")
			),
			"release-public-key.pem": Buffer.from(keys.publicKey)
		};
		const catalog = {
			schemaVersion: 2,
			sourceCommit: "a".repeat(40),
			dirty: true,
			inputFingerprint: "b".repeat(64),
			installers: []
		};
		async function writeFixture() {
			for (const [name, bytes] of Object.entries(files)) await writeFile(join(root, "assets", name), bytes);
			catalog.installers = Object.entries(files)
				.filter(([name]) => name === "install.sh")
				.map(([fileName, bytes]) => ({
					fileName,
					sizeBytes: bytes.length,
					sha256: digest(bytes)
				}));
			await writeFile(join(root, "catalog.json"), JSON.stringify(catalog));
		}
		await writeFixture();
		const validated = await validatePackages(root, keys.publicKey, "linux");
		assert.equal(validated.version, JSON.parse(manifest).version);
		assert.equal(validated.inputFingerprint, catalog.inputFingerprint);
		assert.equal(validated.manifest.artifacts[0].fileName, "client.tar.gz");
		await assert.rejects(validatePackages(root, "different pinned key", "linux"), /validation/);
		const signature = files["release.sig"];
		for (const [field, value] of [
			["publishedAt", undefined],
			["protocol", undefined],
			["protocol", { minimum: 2, maximum: 2 }],
			["artifacts", [{ ...JSON.parse(manifest).artifacts[0], component: "server" }]]
		]) {
			const incomplete = JSON.parse(manifest);
			if (value === undefined) delete incomplete[field];
			else incomplete[field] = value;
			files["release.json"] = Buffer.from(JSON.stringify(incomplete));
			files["release.sig"] = Buffer.from(
				sign("sha256", files["release.json"], {
					key: keys.privateKey,
					padding: constants.RSA_PKCS1_PSS_PADDING,
					saltLength: 32
				}).toString("base64")
			);
			await writeFixture();
			await assert.rejects(validatePackages(root, keys.publicKey, "linux"), /validation/);
		}
		files["release.sig"] = signature;
		files["release.json"] = Buffer.from(manifest.toString().replace("development", "production"));
		await writeFixture();
		await assert.rejects(validatePackages(root, keys.publicKey, "linux"), /validation/);
		files["release.json"] = manifest;
		await writeFixture();
		await assert.rejects(validatePackages(root, keys.publicKey, "windows"));
		await writeFile(join(root, "assets/client.tar.gz"), "tampered");
		await assert.rejects(validatePackages(root, keys.publicKey, "linux"), /validation/);
		await writeFile(join(root, "assets/client.tar.gz"), artifact);
		await writeFile(join(root, "assets/install.sh"), "tampered installer");
		await assert.rejects(validatePackages(root, keys.publicKey, "linux"), /validation/);
		await writeFixture();
		catalog.installers[0].fileName = "release-private-key.pem";
		await writeFile(join(root, "catalog.json"), JSON.stringify(catalog));
		await assert.rejects(validatePackages(root, keys.publicKey, "linux"), /validation/);
		catalog.installers = [];
		await writeFile(join(root, "catalog.json"), JSON.stringify(catalog));
		await assert.rejects(validatePackages(root, keys.publicKey, "linux"), /validation/);
	} finally {
		await rm(root, { recursive: true, force: true });
	}
});

test("development ports validate explicit overrides", () => {
	assert.deepEqual(developmentPorts({}), { api: 5050, web: 5173 });
	assert.deepEqual(developmentPorts({ SKILLHOLD_DEV_API_PORT: "5059", SKILLHOLD_DEV_WEB_PORT: "5179" }), {
		api: 5059,
		web: 5179
	});
	for (const value of ["0", "65536", "12;false", "-1"])
		assert.throws(() => developmentPorts({ SKILLHOLD_DEV_API_PORT: value }));
});

test("Windows builds read shared local signing settings and reserve above existing worktree revisions", async () => {
	const temporary = await mkdtemp(join(tmpdir(), "skillhold-windows-packaging-"));
	try {
		const sourceRoot = join(temporary, "checkout");
		const linked = join(temporary, "linked worktree");
		execFileSync("git", ["init", "-q", sourceRoot]);
		const git = args => execFileSync("git", args, { cwd: sourceRoot });
		git(["-c", "user.name=Test", "-c", "user.email=test@example.invalid", "commit", "-qm", "fixture", "--allow-empty"]);
		git(["worktree", "add", "--detach", "-q", linked]);
		const state = developmentStateRoot(sourceRoot);
		await mkdir(state);
		const configPath = join(state, "windows-packaging.json");
		const version = "0.7.0-dev.abc.dirty";
		const args = (environment = {}, checkout = sourceRoot) =>
			windowsPackageArguments({ sourceRoot: checkout, version, environment });
		await assert.rejects(args(), /Set certificateThumbprint/);
		await writeFile(configPath, "{");
		await assert.rejects(args(), /Invalid JSON in local windows-packaging.json/);
		const thumbprint = "a".repeat(40);
		await writeFile(configPath, "\uFEFF" + JSON.stringify({ certificateThumbprint: thumbprint }));
		await assert.rejects(args({ SKILLHOLD_WINDOWS_PUBLISHER: "CN=Skillhold" }), /publisher containing Development/);
		assert.deepEqual(await args(), [
			"--windows-publisher",
			"CN=Skillhold Development",
			"--windows-certificate-thumbprint",
			thumbprint,
			"--windows-development-sequence",
			"1"
		]);
		await mkdir(join(sourceRoot, ".dev"));
		await writeFile(
			join(sourceRoot, ".dev", "windows-development-sequences.json"),
			JSON.stringify({
				schemaVersion: 1,
				entries: [{ publisher: "cn=skillhold development", coreVersion: "0.7.0", sequence: 8 }]
			})
		);
		assert.equal((await args({}, linked)).at(-1), "9");
		assert.equal((await args()).at(-1), "10");
	} finally {
		await rm(temporary, { recursive: true, force: true });
	}
});
