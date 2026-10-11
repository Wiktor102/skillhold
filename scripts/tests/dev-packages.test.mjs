import { developmentPorts } from "../dev-ports.mjs";
import assert from "node:assert/strict";
import { constants, createHash, generateKeyPairSync, sign } from "node:crypto";
import { execFileSync } from "node:child_process";
import { mkdtemp, mkdir, writeFile, rm } from "node:fs/promises";
import { tmpdir } from "node:os";
import { join } from "node:path";
import test from "node:test";
import { packageIdentityMatches, sourceIdentity, supportedPlatform, validatePackages } from "../dev-packages.mjs";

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
			schemaVersion: 1,
			version: "0.7.0-dev.abc.dirty",
			platforms: [
				{
					platform: "linux",
					architecture: "x64",
					installerFileName: "install.sh",
					artifactFileName: "client.tar.gz"
				}
			],
			assets: Object.entries(files).map(([fileName, bytes]) => ({
				fileName,
				sizeBytes: bytes.length,
				sha256: digest(bytes)
			}))
		};
		for (const [name, bytes] of Object.entries(files)) await writeFile(join(root, "assets", name), bytes);
		await writeFile(join(root, "catalog.json"), JSON.stringify(catalog));
		await validatePackages(root, keys.publicKey, "linux");
		await assert.rejects(validatePackages(root, "different pinned key", "linux"), /trust key differs/);
		// A fresh process must build the verifier even when a previously built DLL exists.
		assert.throws(
			() =>
				execFileSync(
					process.execPath,
					[
						"--input-type=module",
						"-e",
						`import { readFile } from "node:fs/promises";
			 const { validatePackages } = await import(process.argv[1]);
			 await validatePackages(process.argv[2], await readFile(process.argv[3], "utf8"), "linux");`,
						new URL("../dev-packages.mjs", import.meta.url).href,
						root,
						join(root, "assets/release-public-key.pem")
					],
					{ env: { ...process.env, PATH: "" }, stdio: "pipe" }
				),
			/dotnet failed/
		);

		const manifestAsset = catalog.assets.find(item => item.fileName === "release.json");
		for (const field of ["publishedAt", "protocol"]) {
			const incomplete = JSON.parse(manifest);
			delete incomplete[field];
			const bytes = Buffer.from(JSON.stringify(incomplete));
			// Sign the incomplete fixture correctly so rejection exercises shared metadata validation.
			const signature = Buffer.from(
				sign("sha256", bytes, {
					key: keys.privateKey,
					padding: constants.RSA_PKCS1_PSS_PADDING,
					saltLength: 32
				}).toString("base64")
			);
			for (const [name, content] of [
				["release.json", bytes],
				["release.sig", signature]
			]) {
				await writeFile(join(root, "assets", name), content);
				Object.assign(
					catalog.assets.find(item => item.fileName === name),
					{
						sizeBytes: content.length,
						sha256: digest(content)
					}
				);
			}
			await writeFile(join(root, "catalog.json"), JSON.stringify(catalog));
			await assert.rejects(validatePackages(root, keys.publicKey, "linux"), /manifest validation/);
		}
		for (const name of ["release.json", "release.sig"]) {
			await writeFile(join(root, "assets", name), files[name]);
			Object.assign(
				catalog.assets.find(item => item.fileName === name),
				{
					sizeBytes: files[name].length,
					sha256: digest(files[name])
				}
			);
		}

		const alteredManifest = Buffer.from(manifest.toString().replace("development", "production"));
		await writeFile(join(root, "assets/release.json"), alteredManifest);
		manifestAsset.sizeBytes = alteredManifest.length;
		manifestAsset.sha256 = digest(alteredManifest);
		await writeFile(join(root, "catalog.json"), JSON.stringify(catalog));
		await assert.rejects(validatePackages(root, keys.publicKey, "linux"), /signature/);
		await writeFile(join(root, "assets/release.json"), manifest);
		manifestAsset.sizeBytes = manifest.length;
		manifestAsset.sha256 = digest(manifest);
		await writeFile(join(root, "catalog.json"), JSON.stringify(catalog));
		await assert.rejects(validatePackages(root, keys.publicKey, "windows"));
		await writeFile(join(root, "assets/client.tar.gz"), "tampered");
		await assert.rejects(validatePackages(root, keys.publicKey, "linux"), /modified/);
		await writeFile(join(root, "assets/client.tar.gz"), artifact);
		catalog.assets = catalog.assets.filter(item => item.fileName !== "install.sh");
		await writeFile(join(root, "catalog.json"), JSON.stringify(catalog));
		await assert.rejects(validatePackages(root, keys.publicKey, "linux"), /incomplete/);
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
