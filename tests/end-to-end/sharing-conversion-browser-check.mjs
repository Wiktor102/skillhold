// Run against stage05-fixture.py, using only its disposable homes and server.
import assert from "node:assert/strict";
import { mkdir, readFile, readdir, stat, utimes, writeFile } from "node:fs/promises";
import { join, resolve } from "node:path";
import { setTimeout as delay } from "node:timers/promises";
import { controlClient } from "./stage05-client.mjs";
const { chromium } = await import(process.env.PLAYWRIGHT_MODULE ?? "playwright");
const root = resolve(process.argv[2]);
assert.ok(root.startsWith("/tmp/skillhold-stage05-"), "Use a disposable fixture root");
const runtime = JSON.parse(await readFile(join(root, "runtime.json"), "utf8"));
const a = runtime.devices.find(device => device.label === "A");
const b = runtime.devices.find(device => device.label === "B");
const name = "sharing-conversion";
const files = {
	"SKILL.md": Buffer.from("---\nname: sharing-conversion\ndescription: Synthetic sharing fixture\n---\n# Original\r\n"),
	".hidden": Buffer.from("Synthetic hidden supporting file\r\n"),
	"asset.bin": Buffer.from([0, 128, 255, 13, 10])
};
for (const device of [a, b]) {
	assert.equal(device.home, join(root, device.label, "home"));
	const directory = join(device.home, ".agents/skills", name);
	await mkdir(directory, { recursive: true });
	for (const [path, bytes] of Object.entries(files)) {
		await writeFile(join(directory, path), bytes);
		await utimes(join(directory, path), 1_600_000_000, 1_600_000_000);
	}
}
const browser = await chromium.launch({ headless: true });
const context = await browser.newContext({ viewport: { width: 1280, height: 900 } });
const page = await context.newPage();
page.setDefaultTimeout(30_000);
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
async function state(device) {
	return (await context.request.get(`${runtime.web}/api/devices/${device.deviceId}/deployment/`)).json();
}
async function applied(device, skillId) {
	await until(async () => {
		const library = await (await context.request.get(`${runtime.web}/api/library/skills`)).json();
		const skill = library.skills.find(item => item.skillId === skillId);
		return (await state(device)).observed.some(
			item => item.skillId === skillId && item.status === "applied" && item.appliedRevisionId === skill?.revisionId
		);
	}, `applied sharing on ${device.label}`);
}
try {
	await page.goto(runtime.web);
	await page.getByLabel("Owner password").fill(runtime.password);
	await page.getByRole("button", { name: "Sign in", exact: true }).click();
	await page.getByRole("heading", { name: "Library", exact: true }).waitFor();
	const session = await (await context.request.get(`${runtime.web}/api/auth/session`)).json();
	await until(async () => (await state(a)).localSkills.some(item => item.name === name), "personal discovery");
	const personal = (await state(a)).localSkills.find(item => item.name === name);
	await page.goto(`${runtime.web}/devices/${a.deviceId}/local/${personal.skillId}`);
	const responsePromise = page.waitForResponse(
		response =>
			response.url().endsWith("/local-commands") &&
			response.request().method() === "POST" &&
			response.request().postDataJSON().action === "promote"
	);
	await page.getByRole("button", { name: "Share", exact: true }).click();
	const response = await responsePromise;
	const request = response.request().postDataJSON();
	const shared = await response.json();
	assert.equal(shared.status, "ok");
	assert.equal(shared.skillId, personal.skillId);
	await page.waitForURL(`**/skills/${personal.skillId}`, { timeout: 90_000 });
	await page.getByRole("heading", { name, exact: true }).waitFor();
	await applied(a, personal.skillId);
	await applied(b, personal.skillId);
	for (const device of [a, b]) {
		const directory = join(device.home, ".agents/skills", name);
		assert.deepEqual((await readdir(directory)).sort(), Object.keys(files).sort());
		for (const [path, bytes] of Object.entries(files)) {
			assert.deepEqual(await readFile(join(directory, path)), bytes);
			assert.equal((await stat(join(directory, path))).mtimeMs, 1_600_000_000_000);
		}
		assert.equal(
			(await state(device)).localSkills.filter(item => item.name === name && item.relationship !== "following").length,
			0
		);
	}
	const replay = await context.request.post(`${runtime.web}/api/devices/${a.deviceId}/deployment/local-commands`, {
		headers: { "X-CSRF-Token": session.csrfToken },
		data: request
	});
	assert.deepEqual(await replay.json(), shared);
	await controlClient(root, "A", "restart");
	await applied(a, personal.skillId);
	console.log("Sharing preserves identity, adopts both complete folders without rewriting, and replays safely");
	await writeFile(join(b.home, ".agents/skills", name, "SKILL.md"), "# Continued edit from the joined device\r\n");
	await until(
		async () => (await readFile(join(a.home, ".agents/skills", name, "SKILL.md"), "utf8")).includes("Continued edit"),
		"bidirectional edits"
	);
	await page.reload();
	await page.getByRole("textbox", { name: "Edit SKILL.md", exact: true }).fill("# Continued shared editor edit\n");
	await page.getByRole("button", { name: "Save", exact: true }).click();
	await until(
		async () =>
			(await readFile(join(b.home, ".agents/skills", name, "SKILL.md"), "utf8")).includes(
				"Continued shared editor edit"
			),
		"shared editor delivery"
	);
	await applied(a, personal.skillId);
	await applied(b, personal.skillId);
	await page.goto(runtime.web);
	const row = page.getByRole("listitem").filter({ has: page.getByText(name, { exact: true }) });
	await row.getByText("All devices", { exact: true }).waitFor();
	assert.equal(await row.count(), 1);
	assert.equal(await row.getByRole("link", { name, exact: true }).getAttribute("href"), `/skills/${personal.skillId}`);
	assert.equal(await row.locator('a[href*="/local/"]').count(), 0);
	assert.equal(await row.getByRole("button", { name: `Share ${name}`, exact: true }).count(), 0);
	await page.screenshot({ path: join(root, "sharing-conversion.png"), fullPage: true });
	assert.deepEqual(errors, []);
	console.log("Filesystem and web edits continue syncing; Library shows one shared identity; no page errors");
} finally {
	await browser.close();
}
