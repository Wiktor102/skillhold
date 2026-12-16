// Run with the isolated stage05-fixture.py harness. No real personal directories.
// PLAYWRIGHT_MODULE may point to a separately installed Playwright index.mjs.
import assert from "node:assert/strict";
import { readFile, writeFile, mkdir } from "node:fs/promises";
import { resolve, join } from "node:path";
import { setTimeout as delay } from "node:timers/promises";
const { chromium } = await import(process.env.PLAYWRIGHT_MODULE ?? "playwright");
const root = resolve(process.argv[2]);
const runtime = JSON.parse(await readFile(join(root, "runtime.json"), "utf8"));
assert.ok(root.startsWith("/tmp/skillhold-stage05-"), "Use a disposable fixture root");
const evidence = resolve(process.env.EVIDENCE_DIR ?? "docs/implementation/evidence/skill-library");
await mkdir(evidence, { recursive: true });
const a = runtime.devices.find(d => d.label === "A");
const b = runtime.devices.find(d => d.label === "B");
await writeFile(join(a.home, ".cursor/skills/local-fixture/notes.txt"), "Local supporting text\r\n");
const collision = join(b.home, ".agents/skills/browser-skill");
await mkdir(collision, { recursive: true });
await writeFile(join(collision, "SKILL.md"), "This device's private version\r\n");
await writeFile(join(collision, "private.bin"), new Uint8Array([0, 128, 255]));
const system = join(a.home, ".codex/skills/.system/browser-builtin");
await mkdir(system, { recursive: true });
await writeFile(join(system, "SKILL.md"), "# Synthetic Codex built-in\nRead only.\n");
const browser = await chromium.launch({ headless: true });
const context = await browser.newContext({ viewport: { width: 1280, height: 900 } });
const page = await context.newPage();
page.setDefaultTimeout(20_000);
const errors = [];
page.on("pageerror", e => errors.push(e.message));
page.on("dialog", dialog => dialog.accept());
async function until(check, description) {
	const deadline = Date.now() + 75_000;
	do {
		if (await check()) return;
		await delay(500);
	} while (Date.now() < deadline);
	throw new Error(`Timed out waiting for ${description}`);
}
async function waitStatus(id, status) {
	await until(
		() =>
			page.evaluate(
				async ({ device, status }) => {
					const state = await (await fetch(`/api/devices/${device}/deployment/`)).json();
					const skill = (await (await fetch("/api/library/skills")).json()).skills.find(
						s => s.name === "browser-skill"
					);
					return state.observed.some(
						o =>
							o.skillId === skill?.skillId &&
							o.status === status &&
							(status !== "applied" || o.appliedRevisionId === skill.revisionId)
					);
				},
				{ device: id, status }
			),
		`${status} delivery`
	);
}
// The Library list item titled with exactly this skill name.
function libraryRow(name) {
	return page.getByRole("listitem").filter({ has: page.getByText(name, { exact: true }) });
}
async function menuFor(name) {
	await page.getByLabel(`Skill actions for ${name}`, { exact: true }).click();
}
try {
	await page.goto(runtime.web);
	await page.getByLabel("Owner password").fill(runtime.password);
	await page.getByRole("button", { name: "Sign in", exact: true }).click();
	await page.getByRole("heading", { name: "Library", exact: true }).waitFor();
	const search = page.getByRole("searchbox", { name: "Search skills" });
	await search.fill("local-fixture");
	await page.getByRole("link", { name: "local-fixture on Fixture A", exact: true }).waitFor();
	await page.getByRole("link", { name: "local-fixture on Fixture B", exact: true }).waitFor();
	await page.getByText("2 separate copies", { exact: true }).waitFor();
	await search.fill("browser-builtin");
	await page.getByText("No skills match your search.", { exact: true }).waitFor();
	await page.getByRole("button", { name: "More Library options", exact: true }).click();
	await page.getByRole("button", { name: "Show built-in skills", exact: true }).click();
	const builtin = libraryRow("browser-builtin");
	await builtin.getByText("Built-in · Codex", { exact: true }).waitFor({ timeout: 75_000 });
	await builtin.getByRole("link", { name: "browser-builtin on Fixture A", exact: true }).waitFor();
	await page.screenshot({ path: join(evidence, "library.png"), fullPage: true });
	console.log("Library search finds independent same-name locals and opted-in Codex built-ins");

	await builtin.getByRole("link", { name: "browser-builtin", exact: true }).click();
	await page.locator(".cm-content").waitFor();
	assert.match(await page.locator(".cm-content").innerText(), /Synthetic Codex built-in/);
	await page.getByRole("button", { name: "Skill actions", exact: true }).click();
	await page.getByRole("button", { name: "Reload from Fixture A", exact: true }).waitFor();
	assert.equal(
		await page.getByRole("button", { name: /^(Share|Save|Discard|Rename|Add files)$|^Delete from/ }).count(),
		0
	);
	assert.equal(await page.locator(".cm-content[contenteditable=true]").count(), 0);
	console.log("Built-in read succeeds with no mutation controls");

	await page.getByRole("link", { name: "Library", exact: true }).first().click();
	await search.fill("local-fixture");
	await page.getByRole("link", { name: "local-fixture on Fixture A", exact: true }).click();
	await page.getByRole("button", { name: "notes.txt", exact: true }).click();
	await page.locator(".cm-content").fill("Private supporting text edited in browser\n");
	await page.getByRole("button", { name: "Save", exact: true }).click();
	await page.getByText("Saved on this device.", { exact: false }).waitFor();
	assert.equal(
		await readFile(join(a.home, ".cursor/skills/local-fixture/notes.txt"), "utf8"),
		"Private supporting text edited in browser\r\n"
	);
	assert.equal(
		await readFile(join(b.home, ".cursor/skills/local-fixture/notes.txt"), "utf8"),
		"Local supporting text\r\n"
	);
	console.log("Direct private supporting-file editing stays on the owning device");

	await page.getByRole("link", { name: "Library", exact: true }).first().click();
	await page.getByRole("button", { name: "New skill", exact: true }).click();
	await page.getByLabel("Name", { exact: true }).fill("browser-skill");
	await page.getByLabel("Description", { exact: true }).fill("Synthetic browser acceptance");
	await page.getByRole("button", { name: "Create skill", exact: true }).click();
	await page.getByRole("heading", { name: "browser-skill", exact: true }).waitFor();
	await waitStatus(a.deviceId, "applied");
	await waitStatus(b.deviceId, "conflict");
	assert.deepEqual(new Uint8Array(await readFile(join(collision, "private.bin"))), new Uint8Array([0, 128, 255]));
	await page.getByRole("link", { name: "Library", exact: true }).first().click();
	const conflictingSkill = libraryRow("browser-skill");
	await conflictingSkill.getByText("Needs attention", { exact: true }).waitFor({ timeout: 75_000 });
	assert.equal(await conflictingSkill.count(), 1);
	await conflictingSkill.getByRole("link", { name: "browser-skill", exact: true }).click();
	await page.getByRole("heading", { name: "browser-skill", exact: true }).waitFor();
	// Attention opens the device list without a click on "Manage devices".
	await page.getByText("Changed on this device · choose a version", { exact: true }).waitFor({ timeout: 75_000 });
	await menuFor("Fixture B");
	await page.getByRole("button", { name: "Keep this device's version", exact: true }).click();
	await waitStatus(b.deviceId, "local");
	await page.reload();
	const manageDevices = page.getByRole("button", { name: "Manage devices", exact: true });
	await manageDevices.waitFor();
	assert.equal(await manageDevices.getAttribute("aria-expanded"), "false");
	await manageDevices.click();
	await page.getByText("Uses its own version", { exact: true }).waitFor();
	await page.screenshot({ path: join(evidence, "shared-delivery.png"), fullPage: true });
	console.log("Automatic install and preserved name collision resolve into a same-name local exception");

	await page.locator(".cm-content").fill("# Shared edit from the browser\n");
	await page.locator(".cm-content").press("Control+s");
	await page.getByText("Saved. Changes will sync to your devices.", { exact: true }).waitFor();
	await until(
		() =>
			page.evaluate(async () =>
				(
					await (
						await fetch(location.pathname.replace("/skills/", "/api/library/skills/") + "/files/SKILL.md")
					).text()
				).includes("Shared edit from the browser")
			),
		"saved shared content"
	);
	await waitStatus(a.deviceId, "applied");
	assert.equal(
		await readFile(join(a.home, ".agents/skills/browser-skill/SKILL.md"), "utf8"),
		"# Shared edit from the browser\n"
	);
	assert.equal(await readFile(join(collision, "SKILL.md"), "utf8"), "This device's private version\r\n");
	await page.locator(".cm-content").fill("# Unsaved browser draft\n");
	await writeFile(join(a.home, ".agents/skills/browser-skill/SKILL.md"), "# External shared update\n");
	await page
		.getByText("The server has a newer revision. Your draft is unchanged.", { exact: true })
		.waitFor({ timeout: 75_000 });
	assert.match(await page.locator(".cm-content").innerText(), /Unsaved browser draft/);
	await page.getByRole("button", { name: "Discard draft and reload", exact: true }).click();
	await page
		.getByText("The server has a newer revision. Your draft is unchanged.", { exact: true })
		.waitFor({ state: "hidden" });
	console.log("Shared editor keyboard save and remote-arrival draft preservation pass");

	await page.setViewportSize({ width: 390, height: 844 });
	assert.equal(await page.evaluate(() => document.documentElement.scrollWidth > innerWidth + 1), false);
	await page.screenshot({ path: join(evidence, "narrow-skill.png"), fullPage: true });
	await page.setViewportSize({ width: 1280, height: 900 });
	await page.getByRole("button", { name: "Skill actions", exact: true }).click();
	await page.getByRole("button", { name: "Stop sharing…", exact: true }).click();
	await page.getByRole("dialog", { name: "Stop sharing this skill?", exact: true }).waitFor();
	await page
		.getByRole("dialog")
		.getByRole("combobox", { name: /Keep copies/ })
		.selectOption("keep-one");
	await page.getByRole("dialog").getByRole("combobox", { name: "Device", exact: true }).selectOption(a.deviceId);
	await page.screenshot({ path: join(evidence, "stop-sharing.png") });
	await page.getByRole("button", { name: "Stop sharing", exact: true }).click();
	await page
		.getByText("Sharing stopped. Offline devices will apply your choice when they reconnect.", { exact: true })
		.waitFor();
	await waitStatus(a.deviceId, "retained");
	await waitStatus(b.deviceId, "local");
	assert.equal(await readFile(join(collision, "SKILL.md"), "utf8"), "This device's private version\r\n");
	console.log("Explicit stop-sharing retention preserves local exceptions");
	await page.goto(runtime.web + "/devices");
	await page.getByRole("heading", { name: "Devices", exact: true }).waitFor();
	await page.getByText("Fixture A", { exact: true }).waitFor();
	await page.getByText("Fixture B", { exact: true }).waitFor();
	assert.equal(await page.getByRole("link", { name: /^(local-fixture|browser-skill)/ }).count(), 0);
	await page.screenshot({ path: join(evidence, "computers.png"), fullPage: true });
	assert.deepEqual(errors, []);
	console.log("Devices shows paired devices without a duplicate Library; no browser errors");
	console.log("Skill-library real-server browser acceptance passed");
} catch (error) {
	await page.screenshot({ path: "/tmp/skillhold-library-failed.png", fullPage: true }).catch(() => {});
	throw error;
} finally {
	await browser.close();
}
