import { cleanup, render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { MemoryRouter } from "react-router-dom";
import { afterEach, expect, it, vi } from "vitest";
import { LibraryPage } from "./LibraryPage";
afterEach(() => {
	cleanup();
	vi.unstubAllGlobals();
});
const device = {
	deviceId: "laptop",
	name: "Laptop",
	platform: "Linux",
	agentVersion: "1",
	state: "online",
	negotiatedProtocol: 1,
	capabilities: [],
	createdAt: "2026-10-15T00:00:00Z",
	lastSeenAt: null,
	revokedAt: null
};
it("combines shared and computer-specific skills, hides following aliases and filters by computer", async () => {
	vi.stubGlobal(
		"fetch",
		vi.fn(async (url: string) =>
			Response.json(
				url === "/api/devices"
					? { devices: [device], pairings: [] }
					: url.includes("/deployment")
						? {
								targets: [],
								desired: [],
								observed: [],
								lastReportedAt: null,
								localSkills: [
									{
										skillId: "following",
										name: "shared-alias",
										kind: "personal",
										status: "available",
										sharedSkillId: "shared",
										relationship: "following"
									},
									{
										skillId: "local",
										name: "foo",
										kind: "personal",
										status: "available",
										sharedSkillId: "shared",
										relationship: "exception"
									},
									{
										skillId: "builtin",
										name: "system-helper",
										kind: "system",
										status: "available",
										targetIds: ["codex"]
									}
								]
							}
						: {
								skills: [
									{
										skillId: "shared",
										name: "foo",
										isDeleted: false,
										isShared: true,
										validationStatus: "valid"
									},
									{ skillId: "stopped", name: "stopped-copy", isDeleted: false, isShared: false }
								]
							}
			)
		)
	);
	render(
		<QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
			<MemoryRouter>
				<LibraryPage csrfToken="csrf" />
			</MemoryRouter>
		</QueryClientProvider>
	);
	expect(await screen.findByRole("link", { name: /foo · Only on Laptop/ })).toHaveAttribute(
		"href",
		"/devices/laptop/local/local"
	);
	expect(screen.getByRole("link", { name: /foo · Shared/ })).toBeInTheDocument();
	expect(screen.getByRole("link", { name: /system-helper · Built-in · Codex/ })).toBeInTheDocument();
	expect(screen.queryByText(/shared-alias|stopped-copy/)).not.toBeInTheDocument();
	await userEvent.selectOptions(screen.getByRole("combobox", { name: "Location" }), "laptop");
	expect(screen.queryByRole("link", { name: /foo · Shared/ })).not.toBeInTheDocument();
	await userEvent.type(screen.getByRole("searchbox"), "system");
	expect(screen.queryByRole("link", { name: /foo · Only on Laptop/ })).not.toBeInTheDocument();
	expect(screen.getByRole("link", { name: /Built-in · Codex/ })).toBeInTheDocument();
});
