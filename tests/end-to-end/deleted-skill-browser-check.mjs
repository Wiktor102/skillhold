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
const name = "deleted-edits";
const listed = () => page.getByRole("listitem").filter({ has: page.getByText(name, { exact: true }) });
const deletedRow = status => listed().filter({ hasText: `Deleted · ${status}` });
const chip = label => page.getByRole("group", { name: "Show" }).getByRole("button", { name: new RegExp(`^${label}`) });
async function openLibrary(search = "") {
	await page.goto(`${runtime.web}/${search}`);
	await page.getByRole("heading", { name: "Library", exact: true }).waitFor();
	await chip("All").waitFor();
	await page.getByText("Loading device skills…", { exact: true }).waitFor({ state: "detached" });
}
async function attentionCount() {
	return Number((await chip("Needs attention").textContent()).replace("Needs attention", ""));
}
async function capture(file) {
	for (const [label, width, height] of [
		["desktop", 1280, 900],
		["phone", 390, 844]
	]) {
		await page.setViewportSize({ width, height });
		assert.equal(await page.evaluate(() => document.documentElement.scrollWidth > innerWidth + 1), false);
		// Every word of the status stays visible at both widths.
		assert.equal(
			await page
				.locator('[data-cell="end"] span')
				.evaluateAll(spans => spans.some(span => span.scrollWidth > span.clientWidth + 1 && span.clientWidth > 0)),
			false
		);
		await page.screenshot({ path: join(evidence, `${file}-${label}.png`), fullPage: true });
	}
	await page.setViewportSize({ width: 1280, height: 900 });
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
	// Deleted without local edits, so it must never reach the default Library.
	const ordinary = await request("/api/library/skills", {
		operationId: crypto.randomUUID(),
		name: "ordinary-deletion",
		files: [{ relativePath: "SKILL.md", contentBase64: Buffer.from("Synthetic clean copy\n").toString("base64") }]
	});
	async function status(device, expected, skillId = created.skillId) {
		const state = await request(`/api/devices/${device.deviceId}/deployment/`);
		return state.observed.some(item => item.skillId === skillId && item.status === expected);
	}
	for (const device of runtime.devices)
		for (const { skillId } of [created, ordinary])
			await until(() => status(device, "applied", skillId), `automatic delivery on ${device.label}`);
	// Stop the fixture companions so deletion precedes capture of their edits. Suspending one mid-cycle could
	// still upload its edit under the sharing policy it fetched before the deletion.
	for (const device of runtime.devices) {
		await controlClient(root, device.label, "stop");
		await writeFile(
			join(device.home, ".agents/skills/deleted-edits/SKILL.md"),
			`Synthetic private edit ${device.label}\n`
		);
	}
	for (const { skillId, revisionId } of [created, ordinary])
		await request(`/api/library/skills/${skillId}/delete`, {
			operationId: crypto.randomUUID(),
			expectedBaseRevisionId: revisionId
		});
	for (const device of runtime.devices) await controlClient(root, device.label, "start");
	for (const device of runtime.devices) {
		await until(() => status(device, "conflict"), `preserved dirty deletion on ${device.label}`);
		await until(() => status(device, "disabled", ordinary.skillId), `ordinary deletion on ${device.label}`);
	}
	assert.deepEqual((await request("/api/library/conflicts")).conflicts, []);

	// Both affected devices are named in the default Library, without opening Show deleted skills.
	await openLibrary();
	await deletedRow("Unsynced changes on 2 devices").getByText("Fixture A, Fixture B", { exact: true }).waitFor();
	assert.equal(await listed().count(), 1);
	assert.equal(await page.getByText("ordinary-deletion", { exact: true }).count(), 0);
	assert.equal(await attentionCount(), 1);
	await capture("library-unresolved");
	await page.getByRole("searchbox", { name: "Search skills" }).fill("no-such-skill");
	await listed().waitFor({ state: "detached" });
	await page.getByRole("searchbox", { name: "Search skills" }).fill("DELETED-ed");
	await deletedRow("Unsynced changes on 2 devices").waitFor();
	await openLibrary();
	await chip("Needs attention").click();
	await page.getByText("local-fixture", { exact: true }).waitFor({ state: "detached" });
	await deletedRow("Unsynced changes on 2 devices").getByRole("link", { name, exact: true }).click();
	await page.getByRole("heading", { name, exact: true }).waitFor();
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
	await page.setViewportSize({ width: 1280, height: 900 });

	// The kept copy stands alone while the other device still needs a decision.
	await openLibrary();
	await deletedRow("Unsynced changes on Fixture B").waitFor();
	await listed()
		.getByRole("link", { name: `${name} on Fixture A`, exact: true })
		.waitFor();
	assert.equal(await listed().count(), 2);
	assert.equal(await attentionCount(), 1);
	await capture("library-partly-resolved");
	await openLibrary(`?device=${runtime.devices[0].deviceId}`);
	await listed().getByText("Only Fixture A", { exact: false }).waitFor();
	assert.equal(await listed().count(), 1);
	assert.equal(await attentionCount(), 0);
	await openLibrary(`?filter=attention&device=${runtime.devices[1].deviceId}`);
	assert.equal(await listed().count(), 1);

	// Choosing while the device is away settles nothing yet, so the row stays.
	await controlClient(root, runtime.devices[1].label, "stop");
	await deletedRow("Unsynced changes on Fixture B").getByRole("link", { name, exact: true }).click();
	await page.getByLabel("Skill actions for Fixture B", { exact: true }).click();
	await page.getByRole("button", { name: "Discard this device's version", exact: true }).click();
	await until(async () => {
		const state = await request(`/api/devices/${runtime.devices[1].deviceId}/deployment/`);
		return state.desired.some(item => item.skillId === created.skillId && item.action === "discard-local");
	}, "requested discard");
	await openLibrary("?filter=attention");
	await deletedRow("Waiting for Fixture B").waitFor();
	assert.equal(await attentionCount(), 1);
	await controlClient(root, runtime.devices[1].label, "start");
	await until(() => status(runtime.devices[1], "disabled"), "discard-local resolution");

	async function settled() {
		await openLibrary();
		await listed()
			.getByRole("link", { name: `${name} on Fixture A`, exact: true })
			.waitFor();
		assert.equal(await listed().count(), 1, "Only the kept copy remains");
		assert.equal(await listed().getByText("Only Fixture A", { exact: false }).count(), 1);
		assert.equal(await attentionCount(), 0);
	}
	// The companion reports its inventory again right after the resolution.
	await until(async () => {
		const state = await request(`/api/devices/${runtime.devices[1].deviceId}/deployment/`);
		return !state.localSkills.some(item => item.sharedSkillId === created.skillId);
	}, "inventory after the discard");
	await settled();
	await capture("library-resolved");
	await openLibrary("?filter=attention");
	await page.getByText("Nothing needs attention.", { exact: true }).waitFor();
	await page.getByRole("button", { name: "More Library options", exact: true }).click();
	await page.getByRole("button", { name: "Show deleted skills", exact: true }).click();
	await listed().getByRole("link", { name, exact: true }).waitFor();
	assert.equal(await page.getByText("ordinary-deletion", { exact: true }).count(), 1);
	assert.equal(await deletedRow("").count(), 0);

	// Restarted companions run a full cycle and bring nothing back.
	const restarted = Date.now();
	for (const device of runtime.devices) await controlClient(root, device.label, "restart");
	for (const device of runtime.devices)
		await until(async () => {
			const state = await request(`/api/devices/${device.deviceId}/deployment/`);
			return Date.parse(state.lastReportedAt) > restarted + 5_000;
		}, `another report from ${device.label}`);
	await settled();
	assert.equal(
		await readFile(join(runtime.devices[0].home, ".agents/skills/deleted-edits/SKILL.md"), "utf8"),
		"Synthetic private edit A\n"
	);
	await assert.rejects(access(join(runtime.devices[1].home, ".agents/skills/deleted-edits")), { code: "ENOENT" });
	assert.equal((await request(`/api/library/skills/${created.skillId}`)).skill.isDeleted, true);
	assert.deepEqual((await request("/api/library/conflicts")).conflicts, []);
	assert.deepEqual(errors, []);
	console.log(
		"PASS deleted skills with unsent edits are listed by default and under Needs attention until each device keeps or discards its copy; nothing resurfaces at desktop and phone widths"
	);
} finally {
	await browser.close();
}
