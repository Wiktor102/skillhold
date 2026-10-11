import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { render, screen, waitFor } from "@testing-library/react";
import { MemoryRouter } from "react-router-dom";
import { afterEach, expect, it, vi } from "vitest";
import { AppLayout } from "./AppLayout";

afterEach(() => vi.unstubAllGlobals());

function renderLayout(isDevelopment: boolean) {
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
			<MemoryRouter>
				<AppLayout isLoggingOut={false} logoutError={null} onLogout={() => {}} />
			</MemoryRouter>
		</QueryClientProvider>
	);
	return client;
}

it("puts the server-driven DEV pill directly above sign-out with compact identity", async () => {
	const client = renderLayout(true);
	const pill = await screen.findByRole("link", { name: "DEV" });
	expect(pill.nextElementSibling).toBe(screen.getByRole("button", { name: "Sign out" }));
	await waitFor(() => expect(pill).toHaveAttribute("title", "0.1.0 · 01234567 · dirty · downloads stale"));
	client.clear();
});

it("omits DEV for a production server independently of the frontend runtime", async () => {
	const client = renderLayout(false);
	await waitFor(() => expect(client.getQueryData(["bootstrap"])).toBeDefined());
	expect(screen.queryByRole("link", { name: "DEV" })).toBeNull();
	expect(fetch).toHaveBeenCalledTimes(1);
	client.clear();
});
