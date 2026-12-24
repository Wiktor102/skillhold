// Real isolated Development and Production servers with the built dashboard.
// PLAYWRIGHT_MODULE points to an independently installed Playwright module.
import assert from "node:assert/strict";
import { execFileSync, spawn } from "node:child_process";
import { mkdtemp, mkdir, rm, open, writeFile } from "node:fs/promises";
import { tmpdir } from "node:os";
import { resolve, join } from "node:path";
import { randomUUID, generateKeyPairSync, sign, constants, createHash } from "node:crypto";
import { createServer } from "node:net";
const { chromium } = await import(
	process.env.PLAYWRIGHT_MODULE ?? "/tmp/skillhold-stage07-browser-tools/node_modules/playwright/index.mjs"
);
const root = await mkdtemp(join(tmpdir(), "skillhold-stage10-browser-"));
const evidence = resolve(process.env.EVIDENCE_DIR ?? "docs/implementation/evidence/stage10");
await mkdir(evidence, { recursive: true });
// Bytes test signed-catalog delivery only. This is not an installable MSIX.
const fixtureBytes = Buffer.from("SYNTHETIC STAGE10 DOWNLOAD FIXTURE. NOT A WINDOWS PACKAGE.\n");
const hash = bytes => createHash("sha256").update(bytes).digest("hex");
const keys = generateKeyPairSync("rsa", { modulusLength: 3072 });
const publicKey = keys.publicKey.export({ type: "spki", format: "pem" });
const keyPath = join(root, "fixture-public-key.pem");
await writeFile(keyPath, publicKey);
const sourceCommit = "0123456789abcdef0123456789abcdef01234567";
const inputFingerprint = hash(Buffer.from("stage10 fixture inputs"));
const nativeFile = "skillhold-client-0.8.0-windows-x64.msix";
const devRoot = join(root, "development-packages");
const currentBuild = join(root, "current-build.json");
const productionCatalog = join(root, "releases");
await mkdir(join(devRoot, "assets"), { recursive: true });
await mkdir(join(productionCatalog, "0.8.0"), { recursive: true });
async function manifestAt(directory, development, native = true) {
	const name = native ? nativeFile : "skillhold-client-linux-x64.tar.gz";
	const manifest = Buffer.from(
		JSON.stringify({
			schemaVersion: 1,
			version: development ? "0.8.0-dev.0123456789ab" : "0.8.0",
			publishedAt: "2026-10-19T00:00:00Z",
			protocol: { minimum: 1, maximum: 1 },
			trust: development ? "development" : "production",
			artifacts: [
				{
					component: "client",
					platform: native ? "windows" : "linux",
					architecture: "x64",
					fileName: name,
					sha256: hash(fixtureBytes),
					sizeBytes: fixtureBytes.length
				}
			]
		})
	);
	await writeFile(join(directory, name), fixtureBytes);
	await writeFile(join(directory, "release.json"), manifest);
	await writeFile(
		join(directory, "release.sig"),
		sign("sha256", manifest, {
			key: keys.privateKey,
			padding: constants.RSA_PKCS1_PSS_PADDING,
			saltLength: 32
		}).toString("base64")
	);
	await writeFile(join(directory, "release-public-key.pem"), publicKey);
	if (development) {
		const installer = Buffer.from("#!/bin/sh\n# synthetic browser fixture only\n");
		if (!native) await writeFile(join(directory, "install.sh"), installer);
		await writeFile(
			join(devRoot, "catalog.json"),
			JSON.stringify({
				schemaVersion: 2,
				sourceCommit,
				dirty: false,
				inputFingerprint,
				installers: native ? [] : [{ fileName: "install.sh", sha256: hash(installer), sizeBytes: installer.length }]
			})
		);
	}
}
await manifestAt(join(devRoot, "assets"), true);
await manifestAt(join(productionCatalog, "0.8.0"), false);
await writeFile(
	currentBuild,
	JSON.stringify({ version: "0.8.0-dev.0123456789ab", sourceCommit, dirty: false, inputFingerprint })
);
const results = {
	fixture: "Synthetic signed .msix download bytes only; no native Windows installation tested.",
	checks: []
};
const certificatePassword = randomUUID();
execFileSync(
	"openssl",
	[
		"req",
		"-x509",
		"-newkey",
		"rsa:2048",
		"-nodes",
		"-days",
		"1",
		"-subj",
		"/CN=localhost",
		"-addext",
		"subjectAltName=DNS:localhost,IP:127.0.0.1",
		"-keyout",
		join(root, "tls.key"),
		"-out",
		join(root, "tls.crt")
	],
	{ stdio: "ignore" }
);
execFileSync(
	"openssl",
	[
		"pkcs12",
		"-export",
		"-inkey",
		join(root, "tls.key"),
		"-in",
		join(root, "tls.crt"),
		"-out",
		join(root, "tls.pfx"),
		"-passout",
		`pass:${certificatePassword}`
	],
	{ stdio: "ignore" }
);
const browser = await chromium
	.launch({
		headless: true,
		executablePath: process.env.CHROMIUM_PATH ?? "/root/.cache/ms-playwright/chromium-1234/chrome-linux64/chrome"
	})
	.catch(async error => {
		await rm(root, { recursive: true, force: true });
		throw error;
	});
try {
	for (const environment of ["Development", "Production"]) {
		const listener = createServer();
		await new Promise(done => listener.listen(0, "127.0.0.1", done));
		const port = listener.address().port;
		await new Promise(done => listener.close(done));
		const url = `${environment === "Production" ? "https" : "http"}://127.0.0.1:${port}`;
		const secret = randomUUID() + randomUUID();
		const password = "Fixture-only-" + randomUUID();
		const dataRoot = join(root, environment);
		await mkdir(dataRoot);
		const log = await open(join(dataRoot, "server.log"), "w");
		const server = spawn(
			"dotnet",
			[
				resolve("apps/server/bin/Release/net10.0/Skillhold.Server.dll"),
				"--urls",
				url,
				"--contentRoot",
				resolve("apps/server/bin/Release/net10.0"),
				"--webroot",
				resolve("apps/web/dist")
			],
			{
				env: {
					...process.env,
					ASPNETCORE_ENVIRONMENT: environment,
					Kestrel__Certificates__Default__Path: join(root, "tls.pfx"),
					Kestrel__Certificates__Default__Password: certificatePassword,
					Authority__BootstrapSecret: secret,
					Authority__AllowInsecureCookies: environment === "Development" ? "true" : "false",
					Authority__DatabasePath: join(dataRoot, "authority.sqlite3"),
					Library__StoreRoot: join(dataRoot, "store"),
					DevelopmentPackages__Root: devRoot,
					DevelopmentPackages__PublicKeyPath: keyPath,
					DevelopmentPackages__CurrentBuildPath: currentBuild,
					Skillhold__Updates__CatalogRoot: productionCatalog,
					Skillhold__Updates__PublicKeyPath: keyPath,
					Skillhold__Updates__ReleaseOrigin: "https://releases.example.invalid/skillhold"
				},
				stdio: ["ignore", log.fd, log.fd]
			}
		);
		const context = await browser.newContext({
			viewport: { width: 1280, height: 900 },
			colorScheme: "dark",
			ignoreHTTPSErrors: true
		});
		try {
			let ready = false;
			for (let attempt = 0; attempt < 200; attempt++) {
				try {
					if ((await context.request.get(url + "/api/setup/status", { timeout: 1000 })).ok()) {
						ready = true;
						break;
					}
				} catch {}
				if (server.exitCode !== null)
					throw new Error(`${environment} fixture server exited; inspect ${dataRoot}/server.log.`);
				await new Promise(done => setTimeout(done, 100));
			}
			assert.ok(ready, "Fixture startup timed out.");
			const setup = await context.request.post(url + "/api/setup", {
				timeout: 10_000,
				headers: { "X-Skillhold-Bootstrap": secret },
				data: { bootstrapSecret: secret, password }
			});
			assert.ok(setup.ok(), `Fixture setup failed ${setup.status()}`);
			const page = await context.newPage();
			const errors = [];
			page.on("pageerror", error => errors.push(error.message));
			page.setDefaultTimeout(15_000);
			await page.goto(url + "/devices");
			await page.getByRole("heading", { name: "Devices", exact: true }).waitFor();
			await page.waitForLoadState("networkidle", { timeout: 15_000 });

			if (environment === "Development") {
				const pill = page.getByRole("link", { name: "DEV", exact: true });
				await pill.waitFor();
				assert.equal(await page.getByRole("button", { name: "Sign out", exact: true }).innerText(), "Sign out");
				await page.getByRole("button", { name: "Add device", exact: true }).click();
				await page.getByText("Troubleshooting").click();
				await page.getByText(/host's LAN IP/).waitFor();
				const status = await context.request.get(url + "/api/development/packages");
				assert.ok(status.ok());
				const metadata = await status.json();
				assert.ok(
					metadata.platforms.length > 0,
					"Prepare validated development packages before browser acceptance."
				);
				assert.equal(metadata.platforms[0].installerFileName, nativeFile);
				await page.getByRole("button", { name: "Windows", exact: true }).click();
				const nativeLink = page.getByRole("link", { name: "Download Skillhold for Windows", exact: true });
				await nativeLink.waitFor();
				const downloaded = await context.request.get(await nativeLink.getAttribute("href"));
				assert.equal(downloaded.status(), 200);
				assert.equal(hash(await downloaded.body()), hash(fixtureBytes));

				await page.getByText(/Compare its fingerprint and publisher identity/).waitFor();
				assert.equal(
					await page
						.locator("code")
						.filter({ hasText: /install.ps1|Invoke-WebRequest|pwsh/ })
						.count(),
					0
				);
				assert.equal((await context.request.get(url + "/api/development/downloads/install.ps1")).status(), 404);
				await page.getByLabel("Development server address").focus();
				assert.equal(
					await page.getByLabel("Development server address").evaluate(node => node === document.activeElement),
					true
				);

				assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth));
				await page.screenshot({ path: join(evidence, "development-desktop.png"), fullPage: true });
				await page.setViewportSize({ width: 390, height: 844 });
				await page.screenshot({ path: join(evidence, "development-narrow.png"), fullPage: true });
				assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth));
				await page.getByLabel("Development server address").fill("http://192.0.2.10:5173");
				assert.ok(
					(await nativeLink.getAttribute("href")).startsWith("http://192.0.2.10:5173/api/development/downloads/")
				);
				await page.getByRole("button", { name: /I’ve installed it/ }).click();
				await page.getByText(/Allow HTTP for a Development server/).waitFor();
				await page.getByRole("button", { name: /Back/ }).click();
				await page.getByLabel("Development server address").fill("http://fixture.invalid?token=synthetic");
				await page.getByRole("alert").filter({ hasText: "without credentials" }).waitFor();
				assert.equal(await page.getByRole("link", { name: /Download .*installer/ }).count(), 0);
				await writeFile(
					currentBuild,
					JSON.stringify({
						version: "0.8.0-dev.0123456789ab",
						sourceCommit,
						dirty: false,
						inputFingerprint: hash(Buffer.from("newer fixture source"))
					})
				);
				await page.reload();
				await page.getByRole("button", { name: "Add device", exact: true }).click();
				await page.getByText(/Downloads are stale/).waitFor();
				await manifestAt(join(devRoot, "assets"), true, false);
				await page.reload();
				await page.getByRole("button", { name: "Add device", exact: true }).click();
				await page.getByRole("button", { name: "Linux", exact: true }).click();
				await page.getByText("Development files").click();
				await page.getByRole("link", { name: "Download Linux installer", exact: true }).waitFor();
				await page.getByRole("button", { name: "Windows", exact: true }).click();
				await page.getByText("Development build").click();
				assert.equal(await page.getByRole("link", { name: "Download Skillhold for Windows" }).count(), 0);
				await page.getByText(/Windows x64 MSIX packages require/).waitFor();
				results.checks.push(
					"Development native download hash, graphical pairing and certificate guidance, stale and missing Windows, invalid address, keyboard focus, desktop/narrow no overflow"
				);
			} else {
				assert.equal(await page.getByRole("link", { name: "DEV", exact: true }).count(), 0);
				await page.getByRole("button", { name: "Add device", exact: true }).click();
				await page.getByRole("dialog").waitFor();

				assert.equal(await page.getByLabel("Trusted release origin").count(), 0);
				assert.equal((await context.request.get(url + "/api/development/packages")).status(), 404);
				assert.equal((await context.request.get(url + "/api/development/downloads/install.sh")).status(), 404);
				await page.getByRole("button", { name: "Windows", exact: true }).click();
				const catalog = await (await context.request.get(url + "/api/releases")).json();
				assert.equal(catalog.releases.length, 1);
				assert.equal(catalog.releaseOrigin, "https://releases.example.invalid/skillhold/");
				assert.equal(
					await page.getByRole("link", { name: "Download Skillhold for Windows" }).getAttribute("href"),
					`https://releases.example.invalid/skillhold/0.8.0/${nativeFile}`
				);
				assert.equal(
					await page
						.locator("code")
						.filter({ hasText: /install.ps1|Invoke-WebRequest|pwsh/ })
						.count(),
					0
				);
				const trusted = page.getByRole("link", { name: "Download Skillhold for Windows" });
				await trusted.focus();
				assert.equal(await trusted.evaluate(node => node === document.activeElement), true);
				assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth));
				await page.getByRole("button", { name: "Linux", exact: true }).click();
				await page.locator("code").filter({ hasText: "curl -fsSL" }).waitFor();
				await page.screenshot({ path: join(evidence, "production-desktop.png"), fullPage: true });
				await page.setViewportSize({ width: 390, height: 844 });
				await page.screenshot({ path: join(evidence, "production-narrow.png"), fullPage: true });
				assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth));
				results.checks.push(
					"Production signed catalog selection, safe origin, exact native link, Linux command retained, DEV absent/routes unavailable, desktop/narrow and focus"
				);
			}
			assert.deepEqual(errors, []);
			results.checks.push(`${environment}: zero browser page errors`);
		} finally {
			await context.close();
			server.kill("SIGTERM");
			await Promise.race([
				new Promise(done => (server.exitCode !== null ? done() : server.once("exit", done))),
				new Promise(done =>
					setTimeout(() => {
						server.kill("SIGKILL");
						done();
					}, 5000)
				)
			]);
			await log.close();
		}
	}
	await writeFile(join(evidence, "results.json"), JSON.stringify(results, null, 2) + "\n");
	console.log(
		"Stage 10 browser acceptance passed using real isolated servers and synthetic signed download fixtures. Native Windows behavior remains unverified."
	);
} finally {
	await browser.close();
	await rm(root, { recursive: true, force: true });
}
