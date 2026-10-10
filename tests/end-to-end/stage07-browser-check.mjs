// Real owner API and dashboard check. All state and device identities are disposable.
import assert from "node:assert/strict";
import { spawn, execFileSync } from "node:child_process";
import { mkdtemp, mkdir, writeFile, rm, open } from "node:fs/promises";
import { tmpdir } from "node:os";
import { resolve, join } from "node:path";
import { randomUUID } from "node:crypto";
import { createServer } from "node:net";
const { chromium } = await import(process.env.PLAYWRIGHT_MODULE ?? "playwright");
const root = await mkdtemp(join(tmpdir(), "skillhold-stage07-browser-"));
const evidence = resolve("docs/implementation/evidence/stage07");
const listener = createServer();
await new Promise(done => listener.listen(0, "127.0.0.1", done));
const port = listener.address().port;
await new Promise(done => listener.close(done));
const url = `http://127.0.0.1:${port}`;
const secret = randomUUID() + randomUUID();
const password = "Fixture-only-" + randomUUID();
const catalog = join(root, "catalog", "0.7.1");
await mkdir(catalog, { recursive: true });
await mkdir(evidence, { recursive: true });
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
const log = await open(join(root, "server.log"), "w");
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
			ASPNETCORE_ENVIRONMENT: "Development",
			Authority__BootstrapSecret: secret,
			Authority__AllowInsecureCookies: "true",
			Authority__DatabasePath: join(root, "authority.sqlite3"),
			Library__StoreRoot: join(root, "store"),
			Library__CanonicalRoot: join(root, "canonical"),
			Skillhold__Updates__CatalogRoot: join(root, "catalog"),
			Skillhold__Updates__PublicKeyPath: join(root, "public.pem"),
			Skillhold__Updates__ReleaseOrigin: "https://releases.example.invalid/skillhold"
		},
		stdio: ["ignore", log.fd, log.fd]
	}
);
let browser;
try {
	for (let attempt = 0; attempt < 100; attempt++) {
		try {
			if ((await fetch(url + "/api/setup/status")).ok) break;
		} catch {}
		if (server.exitCode !== null) throw new Error("Fixture server exited.");
		await new Promise(done => setTimeout(done, 100));
	}
	browser = await chromium.launch({
		headless: true,
		...(process.env.CHROMIUM_PATH ? { executablePath: process.env.CHROMIUM_PATH } : {})
	});
	const context = await browser.newContext({ viewport: { width: 1280, height: 900 } });
	const page = await context.newPage();
	const errors = [];
	page.on("pageerror", error => errors.push(error.message));
	const setup = await context.request.post(url + "/api/setup", {
		headers: { "X-Skillhold-Bootstrap": secret },
		data: { bootstrapSecret: secret, password }
	});
	assert.ok(setup.ok());
	const csrf = (await setup.json()).csrfToken;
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
	const section = page
		.locator("section")
		.filter({ has: page.getByRole("heading", { name: "Client updates", exact: true }) });
	const release = (await (await context.request.get(url + "/api/releases")).json()).releases[0];
	await section.locator("select").selectOption(release.releaseId);
	await section.getByRole("checkbox", { name: /Linux fixture/ }).check();
	await section.getByRole("button", { name: "Update selected devices", exact: true }).click();
	await section.getByText("Queued. Starts when the client connects.").waitFor();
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
	await section.getByRole("button", { name: "Cancel queued update" }).click();
	await section.getByText("cancelled", { exact: true }).waitFor();
	const cancelled = (await (await context.request.get(url + "/api/updates")).json()).jobs[0];
	assert.equal(cancelled.state, "cancelled");
	assert.deepEqual(errors, []);
	console.log(
		"Real dashboard queued an offline device and cancelled its job; desktop/mobile passed without page errors or horizontal overflow."
	);
} finally {
	await browser?.close();
	server.kill("SIGTERM");
	await new Promise(done => (server.exitCode !== null ? done() : server.once("exit", done)));
	await log.close();
	await rm(root, { recursive: true, force: true });
}
