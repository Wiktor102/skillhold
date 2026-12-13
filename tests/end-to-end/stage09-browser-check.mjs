// Real isolated Development and Production servers with the built dashboard.
// PLAYWRIGHT_MODULE points to an independently installed Playwright module.
import assert from "node:assert/strict";
import { developmentStateRoot } from "../../scripts/dev-state.mjs";
import { execFileSync, spawn } from "node:child_process";
import { mkdtemp, mkdir, rm, open } from "node:fs/promises";
import { tmpdir } from "node:os";
import { resolve, join } from "node:path";
import { randomUUID } from "node:crypto";
import { createServer } from "node:net";
const { chromium } = await import(process.env.PLAYWRIGHT_MODULE ?? "playwright");
const root = await mkdtemp(join(tmpdir(), "skillhold-stage09-browser-"));
const evidence = resolve(process.env.EVIDENCE_DIR ?? "docs/implementation/evidence/stage09");
await mkdir(evidence, { recursive: true });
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
const browser = await chromium.launch({
	headless: true,
	...(process.env.CHROMIUM_PATH ? { executablePath: process.env.CHROMIUM_PATH } : {})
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
					DevelopmentPackages__Root: resolve(process.env.DEV_PACKAGES_ROOT ?? ".dev/packages"),
					DevelopmentPackages__PublicKeyPath: resolve(
						process.env.DEV_PUBLIC_KEY ??
							join(developmentStateRoot(process.cwd()), "trust/release-public-key.pem")
					),
					DevelopmentPackages__CurrentBuildPath: resolve(
						process.env.DEV_CURRENT_BUILD ?? ".dev/current-build.json"
					)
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
					if ((await context.request.get(url + "/api/setup/status")).ok()) {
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
				headers: { "X-Skillhold-Bootstrap": secret },
				data: { bootstrapSecret: secret, password }
			});
			assert.ok(setup.ok(), `Fixture setup failed ${setup.status()}`);
			const page = await context.newPage();
			const errors = [];
			page.on("pageerror", error => errors.push(error.message));
			await page.goto(url + "/devices");
			await page.getByRole("heading", { name: "Devices", exact: true }).waitFor();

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
				for (const platform of metadata.platforms) {
					const name = platform.platform === "windows" ? "Windows" : "Linux";
					await page.getByRole("button", { name, exact: true }).click();
					if (name === "Linux") await page.getByText("Development files").click();
					const link = page.getByRole("link", {
						name: name === "Linux" ? "Download Linux installer" : "Download Skillhold for Windows",
						exact: true
					});
					await link.waitFor();
					assert.equal((await context.request.get(await link.getAttribute("href"))).status(), 200);
				}
				if (!metadata.platforms.some(platform => platform.platform === "windows"))
					assert.equal(await page.getByRole("link", { name: "Download Skillhold for Windows" }).count(), 0);
				await page.screenshot({ path: join(evidence, "development-desktop.png"), fullPage: true });
				await page.setViewportSize({ width: 390, height: 844 });
				await page.screenshot({ path: join(evidence, "development-narrow.png"), fullPage: true });
				assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth));
				await page.getByRole("button", { name: "Linux", exact: true }).click();
				await page.getByLabel("Development server address").fill("http://192.0.2.10:5173");
				assert.ok(
					(await page.locator("code").filter({ hasText: "curl -fsSL" }).textContent()).includes(
						"http://192.0.2.10:5173/api/development/downloads"
					)
				);
				await page.getByLabel("Development server address").fill("http://fixture.invalid?token=synthetic");
				await page.getByRole("alert").filter({ hasText: "without credentials" }).waitFor();
				assert.equal(await page.getByRole("link", { name: /Download .*installer/ }).count(), 0);
			} else {
				assert.equal(await page.getByRole("link", { name: "DEV", exact: true }).count(), 0);
				await page.getByRole("button", { name: "Add device", exact: true }).click();
				await page.getByRole("dialog").waitFor();
				await page.getByText(/Downloads are unavailable/).waitFor();
				assert.equal(await page.getByLabel("Trusted release origin").count(), 0);
				assert.equal((await context.request.get(url + "/api/development/packages")).status(), 404);
				assert.equal((await context.request.get(url + "/api/development/downloads/install.sh")).status(), 404);
				await page.screenshot({ path: join(evidence, "production-desktop.png"), fullPage: true });
			}
			assert.deepEqual(errors, []);
		} finally {
			await context.close();
			server.kill("SIGTERM");
			await new Promise(done => (server.exitCode !== null ? done() : server.once("exit", done)));
			await log.close();
		}
	}
	console.log(
		"Real server DEV/production visibility, downloadable validated platforms, safe LAN commands and desktop/narrow browser checks passed."
	);
} finally {
	await browser.close();
	await rm(root, { recursive: true, force: true });
}
