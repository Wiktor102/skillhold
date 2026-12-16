// Run against stage05-fixture.py in disposable homes only.
import assert from "node:assert/strict";
import { readFile, mkdir } from "node:fs/promises";
import { resolve, join } from "node:path";
import { setTimeout as delay } from "node:timers/promises";
const { chromium } = await import(process.env.PLAYWRIGHT_MODULE ?? "playwright");
const root = resolve(process.argv[2]);
assert.ok(root.startsWith("/tmp/skillhold-stage05-"));
const runtime = JSON.parse(await readFile(join(root, "runtime.json"), "utf8"));
const evidence = resolve(process.env.EVIDENCE_DIR ?? "docs/implementation/evidence/skill-library-retention");
await mkdir(evidence, { recursive: true });
const [a, b] = runtime.devices;
const browser = await chromium.launch({ headless: true });
const page = await browser.newPage({ viewport: { width: 1280, height: 900 }, colorScheme: "dark" });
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
async function status(device, id, expected) {
	return (await request(`/api/devices/${device.deviceId}/deployment/`)).observed.some(
		item => item.skillId === id && item.status === expected
	);
}
try {
	await page.goto(runtime.web);
	await page.getByLabel("Owner password").fill(runtime.password);
	await page.getByRole("button", { name: "Sign in", exact: true }).click();
	await page.getByRole("heading", { name: "Library", exact: true }).waitFor();
	const inventory = await request(`/api/devices/${a.deviceId}/deployment/`);
	const original = inventory.localSkills.find(item => item.location === join(a.home, ".cursor/skills/local-fixture"));
	assert.ok(original);
	const localRoute = `/devices/${a.deviceId}/local/${original.skillId}`;
	await page.locator(`a[href="${localRoute}"]`).click();
	await page.locator(".cm-content").waitFor();
	await page.getByRole("button", { name: "Share", exact: true }).click();
	await page.waitForURL(`**/skills/${original.skillId}`, { timeout: 90_000 });
	for (const device of [a, b]) await until(() => status(device, original.skillId, "applied"), "personal sharing delivery");
	const current = (await request(`/api/library/skills/${original.skillId}`)).skill;
	await request(`/api/library/skills/${original.skillId}/stop-sharing`, {
		operationId: crypto.randomUUID(),
		expectedSharedRevisionId: current.revisionId,
		retention: "keep-one",
		keepOnDeviceId: b.deviceId
	});
	await until(() => status(a, original.skillId, "disabled"), "nonkeeper removal");
	await until(() => status(b, original.skillId, "retained"), "keeper retention");
	await page.goto(runtime.web);
	// Fixture B now has its original and the kept copy, so the row lists every copy instead of opening one.
	await page.getByText("3 separate copies", { exact: true }).waitFor({ timeout: 75_000 });
	await page.getByRole("button", { name: "Copies of local-fixture", exact: true }).click();
	await page.locator(`a[href="${localRoute}"]`).waitFor();
	await page.screenshot({ path: join(evidence, "surviving-original-library.png"), fullPage: true });
	await page.locator(`a[href="${localRoute}"]`).click();
	await page.locator(".cm-content").waitFor();
	await page.getByRole("button", { name: "notes.txt", exact: true }).click();
	await page.locator(".cm-content").fill("Private original after stop\n");
	await page.getByRole("button", { name: "Save", exact: true }).click();
	await page.getByText("Saved on this device.", { exact: true }).waitFor();
	assert.equal(
		await readFile(join(a.home, ".cursor/skills/local-fixture/notes.txt"), "utf8"),
		"Private original after stop\r\n"
	);
	assert.notEqual(
		await readFile(join(b.home, ".agents/skills/local-fixture/notes.txt"), "utf8"),
		"Private original after stop\r\n"
	);
	await page.goto(runtime.web + "/devices");
	await page.getByRole("button", { name: "Actions for Fixture A", exact: true }).click();
	await page.getByRole("link", { name: "View skills", exact: true }).click();
	await page.getByRole("button", { name: "Remove filter: On Fixture A", exact: true }).waitFor();
	await page.getByRole("link", { name: "local-fixture", exact: true }).click();
	await page.waitForURL(`**${localRoute}`);
	console.log("PASS stopped-sharing original remains reachable and privately editable through Library and Devices");

	const shared = await request("/api/library/skills", {
		operationId: crypto.randomUUID(),
		name: "stopped-exception",
		files: [
			{ relativePath: "SKILL.md", contentBase64: Buffer.from("Synthetic original shared bytes\n").toString("base64") }
		]
	});
	for (const device of [a, b]) await until(() => status(device, shared.skillId, "applied"), "exception fixture delivery");
	await page.goto(`${runtime.web}/skills/${shared.skillId}`);
	await page.getByRole("button", { name: "Manage devices", exact: true }).click();
	await page.getByLabel("Skill actions for Fixture B", { exact: true }).click();
	await page.getByRole("button", { name: "Keep a separate version here", exact: true }).click();
	await until(() => status(b, shared.skillId, "local"), "local exception");
	await request(`/api/library/skills/${shared.skillId}/stop-sharing`, {
		operationId: crypto.randomUUID(),
		expectedSharedRevisionId: shared.revisionId,
		retention: "keep-all"
	});
	await until(() => status(a, shared.skillId, "retained"), "stopped shared fixture");
	const local = (await request(`/api/devices/${b.deviceId}/deployment/`)).localSkills.find(
		item => item.sharedSkillId === shared.skillId && item.relationship === "exception"
	);
	assert.ok(local);
	await page.reload();
	await page.getByRole("button", { name: "Start sharing", exact: true }).click();
	await page.locator(`a[href="/devices/${b.deviceId}/local/${local.skillId}"]:visible`).click();
	await page.locator(".cm-content").fill("Explicitly reshared private version\n");
	await page.getByRole("button", { name: "Save", exact: true }).click();
	await page.getByText("Saved on this device.", { exact: true }).waitFor();
	await page.getByRole("button", { name: "Share", exact: true }).waitFor();
	await page.screenshot({ path: join(evidence, "stopped-exception-reshare.png"), fullPage: true });
	await page.setViewportSize({ width: 390, height: 844 });
	assert.equal(await page.evaluate(() => document.documentElement.scrollWidth > innerWidth + 1), false);
	await page.screenshot({ path: join(evidence, "stopped-exception-reshare-narrow.png"), fullPage: true });
	await page.getByRole("button", { name: "Share", exact: true }).click();
	await page.waitForURL(`**/skills/${local.skillId}`, { timeout: 90_000 });
	await until(() => status(b, local.skillId, "applied"), "explicit re-share rejoins chosen folder");
	assert.equal((await request(`/api/library/skills/${shared.skillId}/sharing`)).isShared, false);
	assert.equal((await request(`/api/library/skills/${local.skillId}/sharing`)).isShared, true);
	assert.equal(
		await readFile(join(b.home, ".agents/skills/stopped-exception/SKILL.md"), "utf8"),
		"Explicitly reshared private version\n"
	);
	assert.deepEqual(errors, []);
	console.log(
		"PASS explicit stopped-exception re-share publishes the chosen local identity and rejoins its folder without changing the old global policy"
	);
} catch (error) {
	await page.screenshot({ path: "/tmp/pr22-round2-browser-failed.png", fullPage: true });
	throw error;
} finally {
	await browser.close();
}
