// Real isolated Development and Production servers with the built dashboard.
// See browser-fixture.mjs for what they need.
import assert from "node:assert/strict";
import { developmentStateRoot } from "../../scripts/dev-state.mjs";
import { mkdtemp, rm } from "node:fs/promises";
import { tmpdir } from "node:os";
import { resolve, join } from "node:path";
import { evidenceDirectory, launchBrowser, localhostCertificate, startServer } from "./browser-fixture.mjs";
const root = await mkdtemp(join(tmpdir(), "skillhold-development-downloads-"));
const evidence = await evidenceDirectory("development-downloads");
const env = {
	...localhostCertificate(root),
	DevelopmentPackages__Root: resolve(process.env.DEV_PACKAGES_ROOT ?? ".dev/packages"),
	DevelopmentPackages__PublicKeyPath: resolve(
		process.env.DEV_PUBLIC_KEY ?? join(developmentStateRoot(process.cwd()), "trust/release-public-key.pem")
	),
	DevelopmentPackages__CurrentBuildPath: resolve(process.env.DEV_CURRENT_BUILD ?? ".dev/current-build.json")
};
const browser = await launchBrowser();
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
				await page.getByRole("button", { name: "Linux", exact: true }).click();
				const { serverVersion } = await (await context.request.get(url + "/api/bootstrap")).json();
				const command = await page.locator("code").filter({ hasText: "curl -fsSL" }).textContent();
				assert.ok(
					command.includes(`https://github.com/Wiktor102/skillhold/releases/download/v${serverVersion}/install.sh`)
				);
				assert.ok(command.includes(`--pair --server '${url}'`));
				assert.equal(await page.getByLabel("Trusted release origin").count(), 0);
				assert.equal((await context.request.get(url + "/api/development/packages")).status(), 404);
				assert.equal((await context.request.get(url + "/api/development/downloads/install.sh")).status(), 404);
				await page.screenshot({ path: join(evidence, "production-desktop.png"), fullPage: true });
			}
			assert.deepEqual(errors, []);
		} finally {
			await context.close();
			await server.stop();
		}
	}
	console.log(
		"Real server DEV/production visibility, downloadable validated platforms, safe LAN commands and desktop/narrow browser checks passed."
	);
} finally {
	await browser.close();
	await rm(root, { recursive: true, force: true });
}
