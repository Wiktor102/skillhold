// Run against stage05-fixture.py. All files and processes belong to disposable homes.
import assert from "node:assert/strict";
import { readFile, writeFile, mkdir, access } from "node:fs/promises";
import { resolve, join } from "node:path";
import { setTimeout as delay } from "node:timers/promises";
import { controlClient } from "./stage05-client.mjs";
const { chromium } = await import(process.env.PLAYWRIGHT_MODULE ?? "playwright");
const root = resolve(process.argv[2]);
assert.ok(root.startsWith("/tmp/skillhold-stage05-"), "Use a disposable fixture root");
const runtime = JSON.parse(await readFile(join(root, "runtime.json"), "utf8"));
const evidence = resolve(process.env.EVIDENCE_DIR ?? "docs/implementation/evidence/skill-library-deletion");
await mkdir(evidence, { recursive: true });
const browser = await chromium.launch({ headless: true });
const page = await browser.newPage({ viewport: { width: 1280, height: 900 } });
page.setDefaultTimeout(30_000);
page.on("dialog", dialog => dialog.accept());
const errors = [];
page.on("pageerror", error => errors.push(error.message));
async function until(check, description) {
	const deadline = Date.now() + 90_000;
	do {
		if (await check()) return;
		await delay(500);
	} while (Date.now() < deadline);
	throw new Error(`Timed out waiting for ${description}`);
}
async function request(path, body) {
	return page.evaluate(
		async ({ path, body }) => {
			const session = await (await fetch("/api/auth/session")).json();
			const response = await fetch(
				path,
				body === undefined
					? undefined
					: {
							method: "POST",
							headers: { "Content-Type": "application/json", "X-CSRF-Token": session.csrfToken },
							body: JSON.stringify(body)
						}
			);
			if (!response.ok) throw new Error(`Fixture request failed: ${response.status}`);
			return response.json();
		},
		{ path, body }
	);
}
try {
	await page.goto(runtime.web);
	await page.getByLabel("Owner password").fill(runtime.password);
	await page.getByRole("button", { name: "Sign in", exact: true }).click();
	await page.getByRole("heading", { name: "Library", exact: true }).waitFor();
	const created = await request("/api/library/skills", {
		operationId: crypto.randomUUID(),
		name: "deleted-edits",
		files: [{ relativePath: "SKILL.md", contentBase64: Buffer.from("Synthetic shared original\n").toString("base64") }]
	});
	async function status(device, expected) {
		const state = await request(`/api/devices/${device.deviceId}/deployment/`);
		return state.observed.some(item => item.skillId === created.skillId && item.status === expected);
	}
	for (const device of runtime.devices)
		await until(() => status(device, "applied"), `automatic delivery on ${device.label}`);
	// Stop the fixture companions so deletion precedes capture of their edits. Suspending one mid-cycle could
	// still upload its edit under the sharing policy it fetched before the deletion.
	for (const device of runtime.devices) {
		await controlClient(root, device.label, "stop");
		await writeFile(
			join(device.home, ".agents/skills/deleted-edits/SKILL.md"),
			`Synthetic private edit ${device.label}\n`
		);
	}
	await request(`/api/library/skills/${created.skillId}/delete`, {
		operationId: crypto.randomUUID(),
		expectedBaseRevisionId: created.revisionId
	});
	for (const device of runtime.devices) await controlClient(root, device.label, "start");
	for (const device of runtime.devices)
		await until(() => status(device, "conflict"), `preserved dirty deletion on ${device.label}`);
	assert.deepEqual((await request("/api/library/conflicts")).conflicts, []);
	await page.reload();
	await page.getByRole("button", { name: "More Library options", exact: true }).click();
	await page.getByRole("button", { name: "Show deleted skills", exact: true }).click();
	const row = page.getByRole("listitem").filter({ has: page.getByText("deleted-edits", { exact: true }) });
	await row.getByText("Needs attention", { exact: true }).waitFor({ timeout: 75_000 });
	await row.getByRole("link", { name: "deleted-edits", exact: true }).click();
	await page.getByRole("heading", { name: "deleted-edits", exact: true }).waitFor();
	// Attention opens the device list without a click on "Manage devices".
	const devices = page.getByRole("list", { name: "Devices with deleted-edits", exact: true });
	await devices.getByText("Changed on this device · choose a version", { exact: true }).first().waitFor();
	assert.equal(
		await devices.getByText("Changed on this device · choose a version", { exact: true }).count(),
		runtime.devices.length
	);
	await page.getByLabel("Skill actions for Fixture A", { exact: true }).click();
	await page.getByRole("button", { name: "Keep this device's version", exact: true }).waitFor();
	assert.equal(await page.getByRole("button", { name: "Use this device's version everywhere", exact: true }).count(), 0);
	await page.screenshot({ path: join(evidence, "deleted-dirty-desktop.png"), fullPage: true });
	await page.setViewportSize({ width: 390, height: 844 });
	assert.equal(await page.evaluate(() => document.documentElement.scrollWidth > innerWidth + 1), false);
	await page.screenshot({ path: join(evidence, "deleted-dirty-narrow.png"), fullPage: true });
	await page.getByRole("button", { name: "Keep this device's version", exact: true }).click();
	await until(() => status(runtime.devices[0], "local"), "keep-local resolution");
	await page.reload();
	await page.getByLabel("Skill actions for Fixture B", { exact: true }).click();
	await page.getByRole("button", { name: "Discard this device's version", exact: true }).click();
	await until(() => status(runtime.devices[1], "disabled"), "discard-local resolution");
	assert.equal(
		await readFile(join(runtime.devices[0].home, ".agents/skills/deleted-edits/SKILL.md"), "utf8"),
		"Synthetic private edit A\n"
	);
	await assert.rejects(access(join(runtime.devices[1].home, ".agents/skills/deleted-edits")), { code: "ENOENT" });
	assert.equal((await request(`/api/library/skills/${created.skillId}`)).skill.isDeleted, true);
	assert.deepEqual((await request("/api/library/conflicts")).conflicts, []);
	assert.deepEqual(errors, []);
	console.log(
		"PASS dirty deleted copies remain reachable; keep-local and discard resolve without resurrection at desktop and narrow widths"
	);
} finally {
	await browser.close();
}
