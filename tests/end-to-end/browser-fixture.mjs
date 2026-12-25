// Shared setup for browser checks that own a disposable server and the built dashboard.
// Build both first. Install Playwright separately and set PLAYWRIGHT_MODULE to its
// index.mjs, optionally CHROMIUM_PATH to Chromium.
import assert from "node:assert/strict";
import { execFileSync, spawn } from "node:child_process";
import { randomUUID } from "node:crypto";
import { mkdir, open } from "node:fs/promises";
import { createServer } from "node:net";
import { join, resolve } from "node:path";

export async function launchBrowser() {
	const { chromium } = await import(process.env.PLAYWRIGHT_MODULE ?? "playwright");
	return chromium.launch({
		headless: true,
		...(process.env.CHROMIUM_PATH ? { executablePath: process.env.CHROMIUM_PATH } : {})
	});
}

export async function evidenceDirectory(name) {
	const directory = resolve(process.env.EVIDENCE_DIR ?? `docs/implementation/evidence/${name}`);
	await mkdir(directory, { recursive: true });
	return directory;
}

/** Settings that let a Production server use HTTPS with a certificate only this run trusts. */
export function localhostCertificate(root) {
	const [key, certificate, bundle] = ["tls.key", "tls.crt", "tls.pfx"].map(name => join(root, name));
	const password = randomUUID();
	const openssl = (...args) => execFileSync("openssl", args, { stdio: "ignore" });
	// prettier-ignore
	openssl(
		"req", "-x509", "-newkey", "rsa:2048", "-nodes", "-days", "1", "-subj", "/CN=localhost",
		"-addext", "subjectAltName=DNS:localhost,IP:127.0.0.1", "-keyout", key, "-out", certificate
	);
	openssl("pkcs12", "-export", "-inkey", key, "-in", certificate, "-out", bundle, "-passout", `pass:${password}`);
	return { Kestrel__Certificates__Default__Path: bundle, Kestrel__Certificates__Default__Password: password };
}

async function freePort() {
	const listener = createServer();
	await new Promise(done => listener.listen(0, "127.0.0.1", done));
	const { port } = listener.address();
	await new Promise(done => listener.close(done));
	return port;
}

/** Starts a server that keeps all its state in `dataRoot`. Production uses HTTPS, so pass a certificate in `env`. */
export async function startServer(dataRoot, { environment = "Development", env = {} } = {}) {
	const development = environment === "Development";
	const url = `${development ? "http" : "https"}://127.0.0.1:${await freePort()}`;
	const secret = randomUUID() + randomUUID();
	const password = "Fixture-only-" + randomUUID();
	const output = resolve("apps/server/bin/Release/net10.0");
	await mkdir(dataRoot, { recursive: true });
	const log = await open(join(dataRoot, "server.log"), "w");
	const server = spawn(
		"dotnet",
		[
			join(output, "Skillhold.Server.dll"),
			"--urls",
			url,
			"--contentRoot",
			output,
			"--webroot",
			resolve("apps/web/dist")
		],
		{
			env: {
				...process.env,
				ASPNETCORE_ENVIRONMENT: environment,
				Authority__BootstrapSecret: secret,
				Authority__AllowInsecureCookies: String(development),
				Authority__DatabasePath: join(dataRoot, "authority.sqlite3"),
				Library__StoreRoot: join(dataRoot, "store"),
				...env
			},
			stdio: ["ignore", log.fd, log.fd]
		}
	);
	const exited = new Promise(done => server.once("exit", done));

	return {
		url,
		password,
		/** Waits for the server, then creates the owner account. Leaves `context` signed in and returns its session. */
		async setUp(context) {
			let ready = false;
			for (let attempt = 0; attempt < 200 && !ready; attempt++) {
				try {
					ready = (await context.request.get(url + "/api/setup/status", { timeout: 1000 })).ok();
				} catch {
					// Not listening yet.
				}
				if (server.exitCode !== null)
					throw new Error(`${environment} fixture server exited with ${server.exitCode}.`);
				if (!ready) await new Promise(done => setTimeout(done, 100));
			}
			assert.ok(ready, "Fixture startup timed out.");
			const setup = await context.request.post(url + "/api/setup", {
				headers: { "X-Skillhold-Bootstrap": secret },
				data: { bootstrapSecret: secret, password }
			});
			assert.ok(setup.ok(), `Fixture setup failed ${setup.status()}`);
			return setup.json();
		},
		async stop() {
			server.kill("SIGTERM");
			const forced = setTimeout(() => server.kill("SIGKILL"), 5000);
			await exited;
			clearTimeout(forced);
			await log.close();
		}
	};
}
