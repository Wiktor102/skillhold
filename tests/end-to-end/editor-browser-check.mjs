// Built dashboard and real isolated server. See browser-fixture.mjs for what it needs.
import assert from "node:assert/strict";
import { mkdtemp, rm } from "node:fs/promises";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { randomUUID } from "node:crypto";
import { evidenceDirectory, launchBrowser, startServer } from "./browser-fixture.mjs";
const root = await mkdtemp(join(tmpdir(), "skillhold-editor-"));
const evidence = await evidenceDirectory("editor");
const server = await startServer(root);
const { url, password } = server;
let browser;
try {
	browser = await launchBrowser();
	const context = await browser.newContext({ viewport: { width: 1280, height: 900 }, colorScheme: "dark" });
	const page = await context.newPage();
	const errors = [];
	page.on("pageerror", error => errors.push(error.message));
	let csrf = (await server.setUp(context)).csrfToken;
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
	const draft = content + "unsaved browser bytes\n";
	await editor.fill(draft);
	// The editable frontmatter includes a button that disappears in the conflict view.
	const readDraft = () =>
		editor.evaluate(node => {
			const copy = node.cloneNode(true);
			copy.querySelector("button.skfm-add")?.remove();
			return Array.from(copy.querySelectorAll(".cm-line"), line => line.textContent).join("\n");
		});
	await mutation(`skills/${created.skillId}/revisions`, {
		expectedBaseRevisionId: created.revisionId,
		name: "browser-fixture",
		files: files(content + "remote bytes\n")
	});
	await page.getByText("Newer version on the server.", { exact: true }).waitFor();
	assert.equal(await readDraft(), draft);
	await page.getByRole("link", { name: "Devices", exact: true }).click();
	const blocker = page.getByRole("dialog");
	await blocker.waitFor();
	assert.equal(
		await page.getByRole("button", { name: "Keep editing" }).evaluate(node => node === document.activeElement),
		true
	);
	await page.keyboard.press("Escape");
	await blocker.waitFor({ state: "hidden" });
	assert.equal(await readDraft(), draft);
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
		assert.equal(await readDraft(), draft);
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
	assert.equal(await readDraft(), draft);
	await page.screenshot({ path: join(evidence, "dirty-editor-dark-desktop.png"), fullPage: true });
	await context.setOffline(true);
	const actions = page.getByRole("button", { name: "Skill actions", exact: true });
	await actions.click();
	const refresh = page.getByRole("button", { name: "Refresh", exact: true });
	await refresh.and(page.locator(":disabled")).waitFor();
	assert.equal(await readDraft(), draft);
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
	const loginScreen = page.getByRole("dialog", { name: "Session expired" });
	await loginScreen.waitFor();
	const passwordInput = loginScreen.getByLabel("Owner password");
	const signInButton = loginScreen.getByRole("button", { name: "Sign in", exact: true });
	const isFocused = locator => locator.evaluate(node => node === document.activeElement);
	assert.equal(await isFocused(passwordInput), true);
	await page.keyboard.press("Tab");
	assert.equal(await isFocused(signInButton), true);
	await page.keyboard.press("Escape");
	await page.keyboard.press("Escape");
	await loginScreen.waitFor();
	assert.equal(await editor.isVisible(), false);
	const notice = loginScreen.getByText("Your session expired.");
	for (const colorScheme of ["light", "dark"]) {
		await setColorScheme(colorScheme);
		await assertContrast(notice, `${colorScheme} expired session notice`);
		await page.screenshot({ path: join(evidence, `session-expired-${colorScheme}-desktop.png`) });
	}
	await page.setViewportSize({ width: 390, height: 844 });
	await page.screenshot({ path: join(evidence, "session-expired-dark-narrow.png") });
	assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth));
	const signBackIn = async () => {
		await passwordInput.fill(password);
		await signInButton.click();
		await loginScreen.waitFor({ state: "hidden" });
	};
	await signBackIn();
	assert.equal(await readDraft(), draft);
	await page.waitForFunction(() => document.activeElement?.closest(".cm-content"));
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
	assert.equal(await readDraft(), draft);
	const snapshot = await (await context.request.get(`${url}/api/library/skills/${created.skillId}/snapshot`)).json();
	assert.equal(Buffer.from(snapshot.files[0].contentBase64, "base64").toString(), content + "remote bytes\n");
	page.once("dialog", dialog => void dialog.accept());
	await page.reload();
	await page.getByRole("button", { name: "Open editor", exact: true }).click();
	await editor.waitFor();
	assert.equal(await readDraft(), draft);
	await page.screenshot({ path: join(evidence, "dirty-editor-dark-narrow.png"), fullPage: true });
	assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth));
	// A dialog left open behind the login screen must not block the password field.
	await page.setViewportSize({ width: 1280, height: 900 });
	page.once("dialog", dialog => void dialog.accept());
	await page.goto(url);
	await page.getByRole("button", { name: "New skill", exact: true }).click();
	const createDialog = page.getByRole("dialog", { name: "New skill" });
	await createDialog.getByLabel("Name").fill("half-typed-skill");
	await createDialog.getByLabel("Description").fill("Synthetic half-written description");
	csrf = (await (await context.request.get(url + "/api/auth/session")).json()).csrfToken;
	assert.ok((await context.request.post(url + "/api/auth/logout", { headers: { "X-CSRF-Token": csrf } })).ok());
	await page.evaluate(() => window.dispatchEvent(new Event("online")));
	await loginScreen.waitFor();
	await createDialog.waitFor({ state: "hidden" });
	await signBackIn();
	assert.equal(await createDialog.getByLabel("Name").inputValue(), "half-typed-skill");
	assert.equal(await createDialog.getByLabel("Description").inputValue(), "Synthetic half-written description");
	await createDialog.getByRole("button", { name: "Close" }).click();
	assert.deepEqual(errors, []);
	console.log(
		"Real dirty bytes survived remote revision, blocked navigation, disabled refresh while offline, session expiry/login, an open create dialog, conflict save and reload; keyboard focus and dark desktop/narrow checks passed."
	);
} finally {
	await browser?.close();
	await server.stop();
	await rm(root, { recursive: true, force: true });
}
