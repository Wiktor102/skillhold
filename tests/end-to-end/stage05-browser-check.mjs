// Finish acceptance against an existing isolated Stage 05 fixture. Revokes fixture B.
// The library needs shared skills named browser-workflow and browser-zip, with fenced code in browser-zip.
// Install Playwright separately; PLAYWRIGHT_MODULE may point to its index.mjs.
import { readFile, mkdir } from "node:fs/promises";
import { resolve } from "node:path";
import assert from "node:assert/strict";
const { chromium } = await import(process.env.PLAYWRIGHT_MODULE ?? "playwright");
const root = resolve(process.argv[2]);
const runtime = JSON.parse(await readFile(resolve(root, "runtime.json"), "utf8"));
const web = process.env.STAGE05_WEB_URL ?? "http://127.0.0.1:5173";
const evidence = resolve(process.env.EVIDENCE_DIR ?? "docs/implementation/evidence/stage05");
await mkdir(evidence, { recursive: true });
const browser = await chromium.launch({
	headless: true,
	...(process.env.CHROMIUM_PATH ? { executablePath: process.env.CHROMIUM_PATH } : {})
});
const context = await browser.newContext({
	viewport: { width: 1280, height: 800 }
});
const page = await context.newPage();
const errors = [];
page.on("pageerror", error => errors.push(error.message));
try {
	await page.goto(web);
	await page.getByLabel("Owner password").fill(runtime.password);
	await page.getByRole("button", { name: "Sign in", exact: true }).click();
	await page.getByRole("heading", { name: "Library", exact: true }).waitFor();
	console.log("Real owner sign-in passed");

	if (!process.argv.includes("--verify-revoked")) {
		// The old Conflicts address opens the conflicted skill, or the skills needing attention when there are several.
		const openConflicts = () =>
			page.evaluate(async () => (await (await fetch("/api/library/conflicts")).json()).conflicts);
		const conflicts = await openConflicts();
		const conflicted = [...new Set(conflicts.map(conflict => conflict.skillId))];
		await page.goto(new URL("/conflicts", web).href);
		await page.waitForURL(conflicted.length === 1 ? `**/skills/${conflicted[0]}` : "**/?filter=attention");
		for (const { skillId } of conflicts) {
			await page.goto(new URL(`/skills/${skillId}`, web).href);
			await page.getByRole("button", { name: "Keep the shared version", exact: true }).first().click();
			await page.getByText(/^Kept the shared version\./).waitFor();
			console.log("Real choice to keep the shared version submitted");
		}
		assert.deepEqual(await openConflicts(), []);
		console.log("No real conflict is left");

		await page.getByRole("link", { name: "Devices", exact: true }).click();
		const deviceB = page.getByRole("listitem").filter({
			has: page.getByRole("heading", { name: "Fixture B", exact: true })
		});
		const deviceBId = runtime.devices.find(d => d.label === "B").deviceId;
		await deviceB.getByRole("button", { name: "Actions for Fixture B" }).click();
		await deviceB.getByRole("link", { name: "View skills", exact: true }).click();
		await page.getByRole("button", { name: "Remove filter: On Fixture B" }).waitFor();
		await page.getByRole("link", { name: "browser-zip", exact: true }).waitFor();
		await page.waitForFunction(
			async deviceId => {
				const state = await (await fetch(`/api/devices/${deviceId}/deployment/`)).json();
				const skill = (await (await fetch("/api/library/skills")).json()).skills.find(s => s.name === "browser-zip");
				return state.observed.some(
					s => s.skillId === skill?.skillId && s.targetId === "agents" && s.status === "applied"
				);
			},
			deviceBId,
			{ timeout: 60000 }
		);
		console.log("Real applied observation for a skill in the device's filtered Library passed");

		// Both fixtures own an independent skill with this name.
		const inventory = await page.evaluate(async id => (await fetch(`/api/devices/${id}/deployment/`)).json(), deviceBId);
		const localB = inventory.localSkills.find(s => s.name === "local-fixture" && s.kind === "personal");
		await page.getByRole("link", { name: "local-fixture", exact: true }).click();
		await page.waitForURL(`**/devices/${deviceBId}/local/${localB.skillId}`);
		await page.getByRole("heading", { name: "local-fixture", exact: true }).waitFor();
		console.log("Real Devices link opened this device's independent copy");

		await page.getByRole("link", { name: "Library", exact: true }).click();
		await page.getByRole("link").filter({ hasText: "browser-workflow" }).click();
		await page.getByRole("button", { name: "Skill actions", exact: true }).click();
		page.on("dialog", dialog => dialog.accept());
		await page.getByRole("button", { name: "Delete shared skill…", exact: true }).click();
		await page.getByText("Skill deleted. Its history remains available.").waitFor();
		await page.getByRole("button", { name: "Skill actions", exact: true }).click();
		await page.getByRole("button", { name: "History", exact: true }).click();
		await page
			.locator("button:not([disabled])")
			.filter({ hasText: /^Restore$/ })
			.first()
			.click();
		await page.getByText("Revision restored.").waitFor();
		console.log("Real shared delete and historical restore passed");
	}

	await page.getByRole("link", { name: "Library", exact: true }).first().click();
	await page.getByRole("link").filter({ hasText: "browser-zip" }).click();
	await page.getByRole("button", { name: "Preview", exact: true }).click();
	await page.locator("pre code span").first().waitFor();
	await page.screenshot({ path: resolve(evidence, "editor-preview.png") });
	console.log("Real Markdown preview and syntax highlighting passed");

	await page.getByRole("link", { name: "Settings", exact: true }).click();
	await page.getByText(/^Version /).waitFor();
	assert.equal(await page.getByRole("button", { name: /update/i }).count(), 0);
	await page.screenshot({ path: resolve(evidence, "settings.png") });
	await page.getByRole("link", { name: "Devices", exact: true }).click();
	const deviceB = page.locator("li").filter({
		has: page.getByRole("heading", { name: "Fixture B", exact: true })
	});
	await deviceB.waitFor();
	if (!(await deviceB.getByText("Revoked", { exact: true }).count())) {
		await deviceB.getByRole("button", { name: "Actions for Fixture B" }).click();
		await deviceB.getByRole("button", { name: "Revoke", exact: true }).click();
		await page.getByRole("button", { name: "Revoke access", exact: true }).click();
	}
	await deviceB.getByText("Revoked", { exact: true }).first().waitFor();
	await deviceB.getByRole("button", { name: "Actions for Fixture B" }).click();
	await deviceB.getByRole("button", { name: "Technical details", exact: true }).waitFor();
	assert.equal(await deviceB.getByRole("link", { name: "View skills" }).count(), 0);
	assert.equal(await deviceB.getByRole("button", { name: "Revoke", exact: true }).count(), 0);
	await page.keyboard.press("Escape");
	const config = JSON.parse(await readFile(resolve(root, "B/config/device.json"), "utf8"));
	const response = await fetch(`${runtime.server}/api/devices/me`, {
		headers: {
			Authorization: `Bearer ${config.credential}`,
			"X-Skillhold-Protocol": "1"
		}
	});
	assert.equal(response.status, 401);
	console.log("Real device revocation, withdrawn actions and credential rejection passed");
	await page.screenshot({ path: resolve(evidence, "device-revoked.png") });
	await page.setViewportSize({ width: 390, height: 844 });
	assert.equal(await page.evaluate(() => document.documentElement.scrollWidth > innerWidth), false);
	await page.screenshot({ path: resolve(evidence, "devices-narrow.png") });
	assert.deepEqual(errors, []);
	console.log("Narrow layout and zero uncaught browser errors passed");
} finally {
	await browser.close();
}
