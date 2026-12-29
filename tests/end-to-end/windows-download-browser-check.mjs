// Real isolated Development and Production servers with the built dashboard.
// See browser-fixture.mjs for what they need.
import assert from "node:assert/strict";
import { mkdtemp, mkdir, rm, writeFile } from "node:fs/promises";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { generateKeyPairSync, sign, constants, createHash } from "node:crypto";
import { evidenceDirectory, launchBrowser, localhostCertificate, startServer } from "./browser-fixture.mjs";
const root = await mkdtemp(join(tmpdir(), "skillhold-windows-download-"));
const evidence = await evidenceDirectory("windows-download");
// Bytes test signed-catalog delivery only. This is not an installable MSIX.
const fixtureBytes = Buffer.from("SYNTHETIC WINDOWS DOWNLOAD FIXTURE. NOT A WINDOWS PACKAGE.\n");
const hash = bytes => createHash("sha256").update(bytes).digest("hex");
const keys = generateKeyPairSync("rsa", { modulusLength: 3072 });
const publicKey = keys.publicKey.export({ type: "spki", format: "pem" });
const keyPath = join(root, "fixture-public-key.pem");
await writeFile(keyPath, publicKey);
const sourceCommit = "0123456789abcdef0123456789abcdef01234567";
const inputFingerprint = hash(Buffer.from("windows download fixture inputs"));
const nativeFile = "skillhold-client-0.8.0-windows-x64.msix";
const devRoot = join(root, "development-packages");
const currentBuild = join(root, "current-build.json");
await mkdir(join(devRoot, "assets"), { recursive: true });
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
await writeFile(
	currentBuild,
	JSON.stringify({ version: "0.8.0-dev.0123456789ab", sourceCommit, dirty: false, inputFingerprint })
);
const results = {
	fixture: "Synthetic signed .msix download bytes only; no native Windows installation tested.",
	checks: []
};
const env = {
	...localhostCertificate(root),
	DevelopmentPackages__Root: devRoot,
	DevelopmentPackages__PublicKeyPath: keyPath,
	DevelopmentPackages__CurrentBuildPath: currentBuild
};
const browser = await launchBrowser().catch(async error => {
	await rm(root, { recursive: true, force: true });
	throw error;
});
try {
	for (const environment of ["Development", "Production"]) {
		const server = await startServer(join(root, environment), { environment, env });
		const { url } = server;
		const context = await browser.newContext({
			viewport: { width: 1280, height: 900 },
			colorScheme: "dark",
			ignoreHTTPSErrors: true
		});
		try {
			await server.setUp(context);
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
						.filter({ hasText: /Invoke-WebRequest|pwsh/ })
						.count(),
					0
				);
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
				const catalog = await (await context.request.get(url + "/api/releases")).json();
				const { serverVersion } = await (await context.request.get(url + "/api/bootstrap")).json();
				assert.equal(catalog.isConfigured, false);
				const tag = `https://github.com/Wiktor102/skillhold/releases/download/v${serverVersion}`;
				const dialog = page.getByRole("dialog");
				const choose = name => dialog.getByRole("button", { name }).click();
				/** Checks and captures one screen. Every screen fits both widths and offers at most one download. */
				async function capture(name, link, href) {
					const links = dialog.getByRole("link");
					assert.equal(await links.count(), link ? 1 : 0);
					if (link) assert.equal(await dialog.getByRole("link", { name: link }).getAttribute("href"), href);
					for (const [size, viewport] of Object.entries({
						narrow: { width: 390, height: 844 },
						desktop: { width: 1280, height: 900 }
					})) {
						await page.setViewportSize(viewport);
						assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth));
						await page.screenshot({ path: join(evidence, `production-${name}-${size}.png`), fullPage: true });
					}
				}
				const installer = `${tag}/skillhold-client-${serverVersion}-windows-x64.msix`;
				await capture("1-platform");
				await choose("Windows");
				await capture("2-history");
				await choose(/first time/);
				await capture("3-certificate", "Download certificate", tag + "/Skillhold.cer");
				await dialog.getByText("certutil -hashfile Skillhold.cer SHA256").waitFor();
				await dialog.getByText(/^[0-9a-f]{64}$/).waitFor();
				await choose(/It matches/);
				await dialog.getByText("Install Certificate…").waitFor();
				await capture("4-trust");
				await choose("PowerShell");
				await dialog.getByText(/-addstore TrustedPeople/).waitFor();
				await capture("4-trust-powershell");
				await choose(/It’s set up/);
				await capture("5-download", "Download Skillhold for Windows", installer);
				await choose(/Back/);
				await choose(/Back/);
				await choose(/Back/);
				await choose(/Yes, it has/);
				assert.equal(
					await dialog
						.getByRole("heading", { name: "Install Skillhold" })
						.evaluate(node => node === document.activeElement),
					true
				);
				await capture("5-download-again", "Download Skillhold for Windows", installer);
				await choose(/I’ve installed it/);
				await capture("6-connect");
				await choose(/Back/);
				await choose(/Back/);
				await choose(/Back/);
				await choose("Linux");
				const command = await page.locator("code").filter({ hasText: "curl -fsSL" }).textContent();
				assert.ok(command.includes(tag + "/install.sh"));
				assert.ok(command.includes(`--pair --server '${url}'`));
				await capture("linux");
				results.checks.push(
					"Production GitHub links without a local catalog, one action per screen, certificate before a first Windows install, Linux command, DEV absent/routes unavailable, desktop/narrow and focus"
				);
			}
			assert.deepEqual(errors, []);
			results.checks.push(`${environment}: zero browser page errors`);
		} finally {
			await context.close();
			await server.stop();
		}
	}
	await writeFile(join(evidence, "results.json"), JSON.stringify(results, null, 2) + "\n");
	console.log(
		"Windows download browser acceptance passed using real isolated servers and synthetic signed download fixtures. Native Windows behavior remains unverified."
	);
} finally {
	await browser.close();
	await rm(root, { recursive: true, force: true });
}
