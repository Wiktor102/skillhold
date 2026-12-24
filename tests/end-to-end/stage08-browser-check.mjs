// Built dashboard and real isolated server. Install Playwright separately and set
// PLAYWRIGHT_MODULE to its index.mjs, optionally CHROMIUM_PATH to Chromium.
import assert from "node:assert/strict";
import { spawn } from "node:child_process";
import { mkdtemp, mkdir, rm, open } from "node:fs/promises";
import { tmpdir } from "node:os";
import { resolve, join } from "node:path";
import { randomUUID } from "node:crypto";
import { createServer } from "node:net";
const { chromium } = await import(process.env.PLAYWRIGHT_MODULE ?? "playwright");
const root = await mkdtemp(join(tmpdir(), "skillhold-stage08-browser-"));
const evidence = resolve(process.env.EVIDENCE_DIR ?? "docs/implementation/evidence/stage08");
await mkdir(evidence, { recursive: true });
const listener = createServer();
await new Promise(done => listener.listen(0, "127.0.0.1", done));
const port = listener.address().port;
await new Promise(done => listener.close(done));
const url = `http://127.0.0.1:${port}`;
const secret = randomUUID() + randomUUID();
const password = "Fixture-only-" + randomUUID();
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
			Library__StoreRoot: join(root, "store")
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
	const context = await browser.newContext({ viewport: { width: 1280, height: 900 }, colorScheme: "dark" });
	const page = await context.newPage();
	const errors = [];
	page.on("pageerror", error => errors.push(error.message));
	const setup = await context.request.post(url + "/api/setup", {
		headers: { "X-Skillhold-Bootstrap": secret },
		data: { bootstrapSecret: secret, password }
	});
	assert.ok(setup.ok());
	let csrf = (await setup.json()).csrfToken;
	const code =
		'const message = "Synthetic fixture";\n// Browser syntax acceptance\nexport function fixture() { return message; }\n';
	const files = text => [
		{ relativePath: "SKILL.md", contentBase64: Buffer.from(text).toString("base64"), isExecutable: false },
		{ relativePath: "example.js", contentBase64: Buffer.from(code).toString("base64"), isExecutable: false }
	];
	const content = "---\nname: browser-fixture\ndescription: Synthetic acceptance fixture\n---\n# Browser fixture\n";
	const mutation = async (path, data) => {
		const result = await context.request.post(url + "/api/library/" + path, {
			headers: { "X-CSRF-Token": csrf },
			data: { operationId: randomUUID(), ...data }
		});
		assert.ok(result.ok(), `Library mutation failed: ${result.status()}`);
		return result.json();
	};
	const created = await mutation("skills", { name: "browser-fixture", files: files(content) });
	await page.goto(`${url}/skills/${created.skillId}`);
	const editor = page.getByRole("textbox", { name: "Edit SKILL.md", exact: true });
	await editor.waitFor();
	await editor.fill(content + "unsaved browser bytes\n");
	const draft = await editor.innerText();
	await mutation(`skills/${created.skillId}/revisions`, {
		expectedBaseRevisionId: created.revisionId,
		name: "browser-fixture",
		files: files(content + "remote bytes\n")
	});
	await page.getByText("Newer version on the server.", { exact: true }).waitFor();
	assert.equal(await editor.innerText(), draft);
	await page.getByRole("link", { name: "Devices", exact: true }).click();
	const blocker = page.getByRole("dialog");
	await blocker.waitFor();
	assert.equal(
		await page.getByRole("button", { name: "Keep editing" }).evaluate(node => node === document.activeElement),
		true
	);
	await page.keyboard.press("Escape");
	await blocker.waitFor({ state: "hidden" });
	assert.equal(await editor.innerText(), draft);
	const contrastRatios = async (locator, editorSelection = false) =>
		locator.evaluate((node, selected) => {
			const canvas = document.createElement("canvas");
			canvas.width = canvas.height = 1;
			const context = canvas.getContext("2d");
			const rgba = color => {
				context.clearRect(0, 0, 1, 1);
				context.fillStyle = color;
				context.fillRect(0, 0, 1, 1);
				return [...context.getImageData(0, 0, 1, 1).data].map(value => value / 255);
			};
			const over = (front, back) =>
				front.slice(0, 3).map((value, index) => value * front[3] + back[index] * (1 - front[3]));
			const luminance = channels =>
				channels.reduce(
					(total, value, index) =>
						total +
						(value <= 0.04045 ? value / 12.92 : ((value + 0.055) / 1.055) ** 2.4) *
							[0.2126, 0.7152, 0.0722][index],
					0
				);
			const nodes = selected ? [...node.querySelectorAll(".cm-line, .cm-line span")] : [node];
			return nodes.map(element => {
				const ancestors = [];
				for (let current = element; current; current = current.parentElement) ancestors.unshift(current);
				let background = [1, 1, 1];
				for (const ancestor of ancestors)
					background = over(rgba(getComputedStyle(ancestor).backgroundColor), background);
				if (selected) {
					const selection = node.closest(".cm-editor").querySelector(".cm-selectionBackground");
					if (!selection) throw new Error("Editor selection was not rendered");
					background = over(rgba(getComputedStyle(selection).backgroundColor), background);
				}
				const foreground = getComputedStyle(element, selected ? "::selection" : null).color;
				const values = [luminance(rgba(foreground).slice(0, 3)), luminance(background)].sort((a, b) => a - b);
				return (values[1] + 0.05) / (values[0] + 0.05);
			});
		}, editorSelection);
	const assertContrast = async (locator, label, selection = false) => {
		for (const ratio of await contrastRatios(locator, selection))
			assert.ok(ratio >= 4.5, `${label} contrast was ${ratio.toFixed(2)}:1`);
	};
	const setColorScheme = async colorScheme => {
		await page.emulateMedia({ colorScheme });
		await page.evaluate(() => new Promise(done => requestAnimationFrame(() => requestAnimationFrame(done))));
		await page.evaluate(() =>
			Promise.all(
				document
					.getAnimations()
					.filter(animation => animation.effect.getComputedTiming().iterations !== Infinity)
					.map(animation => animation.finished.catch(() => {}))
			)
		);
	};
	for (const colorScheme of ["dark", "light"]) {
		await setColorScheme(colorScheme);
		assert.equal(await editor.innerText(), draft);
		await assertContrast(
			page.getByRole("status").filter({ hasText: "Newer version on the server." }),
			`${colorScheme} stale warning`
		);
		await assertContrast(page.getByText("Unsaved draft", { exact: true }).first(), `${colorScheme} draft badge`);
		await assertContrast(page.getByRole("button", { name: "Save", exact: true }), `${colorScheme} primary button`);
		await assertContrast(editor, `${colorScheme} editor canvas`);
	}
	await page.getByRole("button", { name: "example.js", exact: true }).click();
	const syntaxEditor = page.getByRole("textbox", { name: "Edit example.js", exact: true });
	await syntaxEditor.waitFor();
	const syntaxBytes = await syntaxEditor.innerText();
	await syntaxEditor.evaluate(node => {
		window.acceptanceEditor = node;
	});
	for (const colorScheme of ["dark", "light", "dark"]) {
		await setColorScheme(colorScheme);
		await syntaxEditor.focus();
		await page.keyboard.press("ArrowRight");
		for (const token of await syntaxEditor.locator(".cm-line span").all())
			await assertContrast(token, `${colorScheme} syntax token`);
		await page.keyboard.press("ControlOrMeta+A");
		await page.waitForFunction(() => document.querySelector(".cm-selectionBackground"));
		assert.ok((await syntaxEditor.locator(".cm-line span").count()) > 0);

		await page.screenshot({ path: join(evidence, `editor-syntax-${colorScheme}-desktop.png`), fullPage: true });
		await assertContrast(syntaxEditor, `${colorScheme} selected editor and syntax`, true);
		assert.equal(await syntaxEditor.innerText(), syntaxBytes);
		assert.equal(await syntaxEditor.evaluate(node => node === window.acceptanceEditor), true);
		await page.screenshot({ path: join(evidence, `editor-syntax-${colorScheme}-desktop.png`), fullPage: true });
	}
	await page.getByRole("button", { name: "SKILL.md", exact: true }).click();
	assert.equal(await editor.innerText(), draft);
	await page.screenshot({ path: join(evidence, "dirty-editor-dark-desktop.png"), fullPage: true });
	await context.setOffline(true);
	const actions = page.getByRole("button", { name: "Skill actions", exact: true });
	await actions.click();
	const refresh = page.getByRole("button", { name: "Refresh", exact: true });
	await refresh.and(page.locator(":disabled")).waitFor();
	assert.equal(await editor.innerText(), draft);
	await page.keyboard.press("Escape");
	await refresh.waitFor({ state: "hidden" });
	assert.equal(await actions.evaluate(node => node === document.activeElement), true);
	await context.setOffline(false);
	await page.evaluate(() => window.dispatchEvent(new Event("online")));
	await actions.click();
	await refresh.and(page.locator(":enabled")).waitFor();
	const refreshed = page.waitForResponse(
		response =>
			response.url() === `${url}/api/library/skills/${created.skillId}` && response.request().method() === "GET"
	);
	await refresh.click();
	assert.ok((await refreshed).ok());
	await page.getByText("Newer version on the server.", { exact: true }).waitFor();
	await editor.focus();
	const logout = await context.request.post(url + "/api/auth/logout", { headers: { "X-CSRF-Token": csrf } });
	assert.ok(logout.ok());
	await page.evaluate(() => window.dispatchEvent(new Event("online")));
	const loginDialog = page.getByRole("dialog", { name: "Sign in again" });
	await loginDialog.waitFor();
	const passwordInput = loginDialog.getByLabel("Owner password");
	assert.equal(await passwordInput.evaluate(node => node === document.activeElement), true);
	await page.keyboard.press("Shift+Tab");
	assert.equal(
		await loginDialog
			.getByRole("button", { name: "Sign in", exact: true })
			.evaluate(node => node === document.activeElement),
		true
	);
	await page.keyboard.press("Tab");
	assert.equal(await passwordInput.evaluate(node => node === document.activeElement), true);
	assert.equal(await editor.innerText(), draft);
	await page.setViewportSize({ width: 390, height: 844 });
	await page.screenshot({ path: join(evidence, "session-expired-dark-narrow.png"), fullPage: true });
	assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth));
	await passwordInput.fill(password);
	await loginDialog.getByRole("button", { name: "Sign in", exact: true }).click();
	await loginDialog.waitFor({ state: "hidden" });
	assert.equal(await editor.innerText(), draft);
	assert.equal(await editor.evaluate(node => node === document.activeElement), true);
	csrf = (await (await context.request.get(url + "/api/auth/session")).json()).csrfToken;
	const saveResponse = page.waitForResponse(
		response => response.url().endsWith(`/skills/${created.skillId}/revisions`) && response.request().method() === "POST"
	);
	await page.getByRole("button", { name: "Save", exact: true }).click();
	const response = await saveResponse;
	const responseData = await response.json();
	assert.equal(response.status(), 200);
	assert.equal(responseData.outcome, "conflict");
	await page.getByRole("region", { name: "The shared version changed while you were editing" }).waitFor();
	await page.getByRole("group", { name: "Yours", exact: true }).waitFor();
	// The editor folds away while there are two versions to choose from.
	await page.getByRole("button", { name: "Open editor", exact: true }).click();
	assert.equal(await editor.innerText(), draft);
	const snapshot = await (await context.request.get(`${url}/api/library/skills/${created.skillId}/snapshot`)).json();
	assert.equal(Buffer.from(snapshot.files[0].contentBase64, "base64").toString(), content + "remote bytes\n");
	page.once("dialog", dialog => void dialog.accept());
	await page.reload();
	await page.getByRole("button", { name: "Open editor", exact: true }).click();
	await editor.waitFor();
	assert.equal(await editor.innerText(), draft);
	await page.screenshot({ path: join(evidence, "dirty-editor-dark-narrow.png"), fullPage: true });
	assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth));
	assert.deepEqual(errors, []);
	console.log(
		"Real dirty bytes survived remote revision, blocked navigation, disabled refresh while offline, session expiry/login, conflict save and reload; keyboard focus and dark desktop/narrow checks passed."
	);
} finally {
	await browser?.close();
	server.kill("SIGTERM");
	await new Promise(done => (server.exitCode !== null ? done() : server.once("exit", done)));
	await log.close();
	await rm(root, { recursive: true, force: true });
}
