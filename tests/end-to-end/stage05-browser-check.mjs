// Finish acceptance against an existing isolated Stage 05 fixture. Revokes fixture B.
// Install Playwright separately; PLAYWRIGHT_MODULE may point to its index.mjs.
import { readFile, mkdir } from "node:fs/promises";
import { resolve } from "node:path";
import assert from "node:assert/strict";
const { chromium } = await import(
  process.env.PLAYWRIGHT_MODULE ?? "playwright"
);
const root = resolve(process.argv[2]);
const runtime = JSON.parse(
  await readFile(resolve(root, "runtime.json"), "utf8"),
);
const evidence = resolve("docs/implementation/evidence/stage05");
await mkdir(evidence, { recursive: true });
const browser = await chromium.launch({ headless: true });
const context = await browser.newContext({
  viewport: { width: 1280, height: 800 },
});
const page = await context.newPage();
const errors = [];
page.on("pageerror", (error) => errors.push(error.message));
try {
  await page.goto(process.env.STAGE05_WEB_URL ?? "http://127.0.0.1:5173");
  await page.getByLabel("Owner password").fill(runtime.password);
  await page.getByRole("button", { name: "Sign in", exact: true }).click();
  await page.getByRole("heading", { name: "Library", exact: true }).waitFor();
  console.log("Real owner sign-in passed");

  if (!process.argv.includes("--verify-revoked")) {
    await page.getByRole("link", { name: "Conflicts", exact: true }).click();
    await page
      .getByRole("button", { name: "Keep canonical", exact: true })
      .first()
      .or(page.getByText("No unresolved conflicts."))
      .first()
      .waitFor();
    if (
      await page
        .getByRole("button", { name: "Keep canonical", exact: true })
        .count()
    ) {
      await page
        .getByRole("button", { name: "Keep canonical", exact: true })
        .first()
        .click();
      console.log("Real Keep canonical resolution submitted");
    }
    await page.getByText("No unresolved conflicts.").waitFor();
    console.log("Real conflict list has no unresolved variants");

    await page.getByRole("link", { name: "Devices", exact: true }).click();
    const deviceB = page
      .locator("article")
      .filter({
        has: page.getByRole("heading", { name: "Fixture B", exact: true }),
      });
    const target = deviceB
      .locator("fieldset")
      .filter({
        has: page.locator("legend").filter({ hasText: "claude-code" }),
      });
    const checkbox = target.getByRole("checkbox", {
      name: "browser-zip",
      exact: true,
    });
    await checkbox.waitFor();
    if (!(await checkbox.isChecked())) await checkbox.click();
    await page.waitForFunction(
      async (deviceId) => {
        const state = await (
          await fetch(`/api/devices/${deviceId}/deployment/`)
        ).json();
        const skill = (
          await (await fetch("/api/library/skills")).json()
        ).skills.find((s) => s.name === "browser-zip");
        return state.observed.some(
          (s) =>
            s.skillId === skill?.skillId &&
            s.targetId === "claude-code" &&
            s.status === "applied",
        );
      },
      runtime.devices.find((d) => d.label === "B").deviceId,
      { timeout: 60000 },
    );
    console.log(
      "Real disabled target re-enable and applied observation passed",
    );

    await page.getByRole("link", { name: "Library", exact: true }).click();
    await page
      .getByRole("link")
      .filter({ hasText: "browser-workflow" })
      .click();
    await page
      .getByRole("button", { name: "Delete shared skill", exact: true })
      .waitFor();
    page.on("dialog", (dialog) => dialog.accept());
    await page
      .getByRole("button", { name: "Delete shared skill", exact: true })
      .click();
    await page
      .getByText("Skill deleted. Its history remains available.")
      .waitFor();
    await page.getByRole("button", { name: "History", exact: true }).click();
    await page
      .getByRole("button", { name: "Restore", exact: true })
      .filter({ visible: true })
      .first()
      .waitFor();
    await page
      .locator("button:not([disabled])")
      .filter({ hasText: /^Restore$/ })
      .first()
      .click();
    await page.getByText("Revision restored.").waitFor();
    console.log("Real shared delete and historical restore passed");
  }

  await page
    .getByRole("link", { name: "Library", exact: true })
    .first()
    .click();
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
  const deviceB = page
    .locator("article")
    .filter({
      has: page.getByRole("heading", { name: "Fixture B", exact: true }),
    });
  await deviceB.waitFor();
  if (
    await deviceB
      .getByRole("button", { name: "Revoke credential", exact: true })
      .count()
  )
    await deviceB
      .getByRole("button", { name: "Revoke credential", exact: true })
      .click();
  await deviceB.getByText("Revoked", { exact: true }).first().waitFor();
  assert.equal(
    await deviceB.locator("input[type=checkbox]:not([disabled])").count(),
    0,
  );
  const config = JSON.parse(
    await readFile(resolve(root, "B/config/device.json"), "utf8"),
  );
  const response = await fetch(`${runtime.server}/api/devices/me`, {
    headers: {
      Authorization: `Bearer ${config.credential}`,
      "X-Skillhold-Protocol": "1",
    },
  });
  assert.equal(response.status, 401);
  console.log(
    "Real device revocation, disabled selections and credential rejection passed",
  );
  await page.screenshot({ path: resolve(evidence, "device-revoked.png") });
  await page.setViewportSize({ width: 390, height: 844 });
  assert.equal(
    await page.evaluate(
      () => document.documentElement.scrollWidth > innerWidth,
    ),
    false,
  );
  await page.screenshot({ path: resolve(evidence, "devices-narrow.png") });
  assert.deepEqual(errors, []);
  console.log("Narrow layout and zero uncaught browser errors passed");
} finally {
  await browser.close();
}
