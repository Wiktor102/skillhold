// Real owner API and dashboard check. All state and device identities are disposable.
import assert from "node:assert/strict";
import { execFileSync } from "node:child_process";
import { mkdtemp, mkdir, writeFile, rm } from "node:fs/promises";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { evidenceDirectory, launchBrowser, startServer } from "./browser-fixture.mjs";
const root = await mkdtemp(join(tmpdir(), "skillhold-device-updates-"));
const evidence = await evidenceDirectory("device-updates");
const catalog = join(root, "catalog", "0.7.1");
await mkdir(catalog, { recursive: true });
execFileSync(
	"openssl",
	["genpkey", "-algorithm", "RSA", "-pkeyopt", "rsa_keygen_bits:3072", "-out", join(root, "private.pem")],
	{ stdio: "ignore" }
);
execFileSync("openssl", ["pkey", "-in", join(root, "private.pem"), "-pubout", "-out", join(root, "public.pem")], {
	stdio: "ignore"
});
await writeFile(
	join(catalog, "release.json"),
	JSON.stringify({
		schemaVersion: 1,
		version: "0.7.1",
		publishedAt: new Date().toISOString(),
		protocol: { minimum: 1, maximum: 1 },
		trust: "production",
		artifacts: [
			{
				component: "client",
				platform: "linux",
				architecture: "x64",
				fileName: "fixture.tar.gz",
				sha256: "a".repeat(64),
				sizeBytes: 1
			}
		]
	})
);
const signature = execFileSync("openssl", [
	"dgst",
	"-sha256",
	"-sign",
	join(root, "private.pem"),
	"-sigopt",
	"rsa_padding_mode:pss",
	"-sigopt",
	"rsa_pss_saltlen:32",
	join(catalog, "release.json")
]);
await writeFile(join(catalog, "release.sig"), signature.toString("base64"));
const server = await startServer(root, {
	env: {
		Skillhold__Updates__CatalogRoot: join(root, "catalog"),
		Skillhold__Updates__PublicKeyPath: join(root, "public.pem"),
		Skillhold__Updates__ReleaseOrigin: "https://releases.example.invalid/skillhold"
	}
});
const { url } = server;
let browser;
try {
	browser = await launchBrowser();
	const context = await browser.newContext({ viewport: { width: 1280, height: 900 } });
	const page = await context.newPage();
	const errors = [];
	page.on("pageerror", error => errors.push(error.message));
	const csrf = (await server.setUp(context)).csrfToken;
	const begin = await context.request.post(url + "/api/pairings", {
		data: {
			name: "Linux fixture",
			platform: "linux-x64",
			agentVersion: "0.7.0",
			protocol: { minimum: 1, maximum: 1, preferred: 1 },
			capabilities: ["remote-updates-v1"]
		}
	});
	assert.ok(begin.ok());
	const pairing = await begin.json();
	assert.ok(
		(
			await context.request.post(`${url}/api/pairings/${pairing.pairingId}/approve`, {
				headers: { "X-CSRF-Token": csrf }
			})
		).ok()
	);
	assert.ok(
		(
			await context.request.post(`${url}/api/pairings/${pairing.pairingId}/claim`, {
				headers: { Authorization: `Bearer ${pairing.pendingSecret}`, "X-Skillhold-Protocol": "1" }
			})
		).ok()
	);
	await page.goto(url + "/devices");
	const section = page.getByRole("listitem").filter({ hasText: "Linux fixture" });
	await page.getByRole("button", { name: "Choose version…" }).click();
	const picker = page.getByRole("dialog");
	assert.ok(await picker.getByRole("checkbox", { name: /Linux fixture/ }).isChecked());
	await picker.getByRole("button", { name: "Update 1 device" }).click();
	await section.getByText("Queued · Cancel").waitFor();
	const jobs = (await (await context.request.get(url + "/api/updates")).json()).jobs;
	assert.equal(jobs.length, 1);
	assert.equal(jobs[0].state, "queued");
	await section.scrollIntoViewIfNeeded();
	await page.screenshot({ path: join(evidence, "updates-desktop.png"), fullPage: true });
	await page.setViewportSize({ width: 390, height: 844 });
	await page.screenshot({ path: join(evidence, "updates-mobile.png"), fullPage: true });
	const overflow = await page.evaluate(() => ({
		width: document.documentElement.scrollWidth,
		elements: [...document.querySelectorAll("main *")]
			.filter(element => element.getBoundingClientRect().right > innerWidth + 1)
			.map(element => `${element.tagName}.${element.className}`)
			.slice(0, 15)
	}));
	assert.ok(overflow.width <= 390, JSON.stringify(overflow));
	await section.getByRole("button", { name: "Queued · Cancel" }).click();
	await section.getByText("Update to 0.7.1", { exact: true }).waitFor();
	const cancelled = (await (await context.request.get(url + "/api/updates")).json()).jobs[0];
	assert.equal(cancelled.state, "cancelled");
	assert.deepEqual(errors, []);
	console.log(
		"Real dashboard queued an offline device and cancelled its job; desktop/mobile passed without page errors or horizontal overflow."
	);
} finally {
	await browser?.close();
	await server.stop();
	await rm(root, { recursive: true, force: true });
}
