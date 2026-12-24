import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { render, screen, waitFor } from "@testing-library/react";
import { MemoryRouter } from "react-router-dom";
import { afterEach, expect, it, vi } from "vitest";
import { AppLayout } from "./AppLayout";

afterEach(() => vi.unstubAllGlobals());

function renderLayout(isDevelopment: boolean, path = "/") {
	vi.stubGlobal(
		"fetch",
		vi.fn(
			async (url: string) =>
				new Response(
					JSON.stringify(
						url === "/api/bootstrap"
							? {
									serverVersion: "0.1.0",
									protocol: { minimum: 1, maximum: 1, preferred: 1 },
									capabilities: [],
									isDevelopment
								}
							: {
									version: "0.1.0",
									sourceCommit: "0123456789",
									dirty: true,
									stale: true,
									platforms: [],
									windowsPrerequisite: "fixture",
									inputFingerprint: "fixture",
									builtAt: null
								}
					),
					{ status: 200 }
				)
		)
	);
	const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
	render(
		<QueryClientProvider client={client}>
			<MemoryRouter initialEntries={[path]}>
				<AppLayout isLoggingOut={false} logoutError={null} onLogout={() => {}} />
			</MemoryRouter>
		</QueryClientProvider>
	);
	return client;
}

it("shows the server-driven DEV pill beside the connection status with compact identity", async () => {
	const client = renderLayout(true);
	const pill = await screen.findByRole("link", { name: "DEV" });
	expect(pill.parentElement).toBe(screen.getByText("Live").parentElement);
	await waitFor(() => expect(pill).toHaveAttribute("title", "0.1.0 · 01234567 · dirty · downloads stale"));
	client.clear();
});

it("omits DEV for a production server independently of the frontend runtime", async () => {
	const client = renderLayout(false);
	await waitFor(() => expect(client.getQueryData(["bootstrap"])).toBeDefined());
	expect(screen.queryByRole("link", { name: "DEV" })).toBeNull();
	expect(screen.getByText("Version 0.1.0")).toBeInTheDocument();
	expect(fetch).toHaveBeenCalledTimes(1);
	client.clear();
});

it.each(["/skills/shared-id", "/devices/laptop/local/local-id"])("highlights Library, not Devices, on %s", async path => {
	const client = renderLayout(false, path);
	await waitFor(() => expect(client.getQueryData(["bootstrap"])).toBeDefined());
	const library = screen.getByRole("link", { name: "Library" });
	const devices = screen.getByRole("link", { name: "Devices" });
	expect(library.classList).toHaveLength(2);
	expect(devices.classList).toHaveLength(1);
	expect(devices).not.toHaveAttribute("aria-current");
	client.clear();
});
