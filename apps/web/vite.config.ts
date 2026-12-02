import react from "@vitejs/plugin-react";
import { defineConfig, loadEnv } from "vite";

export default defineConfig(({ mode }) => {
	const env = loadEnv(mode, process.cwd(), "");
	const apiProxyTarget = env.VITE_API_PROXY_TARGET || "http://127.0.0.1:5050";

	return {
		plugins: [react()],
		build: {
			rollupOptions: {
				input: { dashboard: "index.html", about: "about/index.html", setupGuide: "about/setup.html" }
			}
		},
		server: {
			host: "0.0.0.0",
			proxy: {
				"/api": { target: apiProxyTarget, changeOrigin: true },
				"/hubs": { target: apiProxyTarget, changeOrigin: true, ws: true }
			}
		}
	};
});
