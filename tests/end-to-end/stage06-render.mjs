// Render the actual install instructions for visual inspection when the collaborative
// browser cannot reach the development port. This verifies layout only.
import { createRequire } from "node:module";
import { readFile, readdir, writeFile } from "node:fs/promises";
import { fileURLToPath, pathToFileURL } from "node:url";
import path from "node:path";

const root = fileURLToPath(new URL("../../", import.meta.url));
const app = path.join(root, "apps/web");
const require = createRequire(path.join(app, "package.json"));
const React = require("react");
const { renderToStaticMarkup } = require("react-dom/server");
const { createServer } = await import(pathToFileURL(require.resolve("vite")));
globalThis.window = {
	location: { origin: "https://dashboard.example.invalid" }
};
const vite = await createServer({
	root: app,
	server: { middlewareMode: true },
	appType: "custom",
	// Load one copy, so the components find the client provided below.
	ssr: { noExternal: ["@tanstack/react-query"] }
});
try {
	const { InstallInstructions } = await vite.ssrLoadModule("/src/components/InstallInstructions.tsx");
	const { QueryClient, QueryClientProvider } = await vite.ssrLoadModule("@tanstack/react-query");
	const client = new QueryClient();
	client.setQueryData(["bootstrap"], { isDevelopment: false });
	client.setQueryData(["releases"], { releaseOrigin: "https://releases.example.invalid/skillhold", releases: [] });
	const html = renderToStaticMarkup(
		React.createElement(
			QueryClientProvider,
			{ client },
			React.createElement(InstallInstructions, {
				serverOrigin: "https://dashboard.example.invalid"
			})
		)
	).replace("<dialog ", "<dialog open ");
	// Cancel the cache timers that would keep this process running.
	client.clear();
	const assets = path.join(app, "dist/assets");
	const cssFile = (await readdir(assets)).find(name => /^index-.*\.css$/.test(name));
	const css = await readFile(path.join(assets, cssFile), "utf8");
	const output = `<!doctype html><html><head><meta name="viewport" content="width=device-width, initial-scale=1"><style>${css}</style></head><body>${html}</body></html>`;
	await writeFile(process.argv[2] ?? "/tmp/skillhold-stage06-devices.html", output);
	console.log("Rendered synthetic install instructions from actual product components.");
} finally {
	await vite.close();
}
