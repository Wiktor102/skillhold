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
it.each([false, true])("combines shared and computer-specific skills and retains dirty following rows: %s", async dirty => {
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
								observed: dirty
									? [
											{
												skillId: "shared",
												targetId: "agents",
												status: "conflict",
												errorCode: "versions_differ"
											}
										]
									: [],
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
										isDeleted: dirty,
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
	expect(await screen.findByRole("link", { name: /foo.*Only on Laptop/ })).toHaveAttribute(
		"href",
		"/devices/laptop/local/local"
	);
	if (dirty) expect(screen.queryByRole("link", { name: /foo.*Shared/ })).not.toBeInTheDocument();
	else expect(screen.getByRole("link", { name: /foo.*Shared/ })).toBeInTheDocument();
	expect(screen.getByRole("link", { name: /system-helper.*Built-in · Codex/ })).toBeInTheDocument();
	if (dirty) expect(screen.getByRole("link", { name: /shared-alias/ })).toHaveAttribute("href", "/skills/shared");
	else expect(screen.queryByText(/shared-alias/)).not.toBeInTheDocument();
	expect(screen.queryByText(/stopped-copy/)).not.toBeInTheDocument();
	await userEvent.selectOptions(screen.getByRole("combobox", { name: "Location" }), "laptop");
	expect(screen.queryByRole("link", { name: /foo.*Shared/ })).not.toBeInTheDocument();
	await userEvent.type(screen.getByRole("searchbox"), "system");
	expect(screen.queryByRole("link", { name: /foo.*Only on Laptop/ })).not.toBeInTheDocument();
	expect(screen.getByRole("link", { name: /Built-in · Codex/ })).toBeInTheDocument();
});

it.each([false, true])("keeps an available original reachable after sharing stops or is deleted: %s", async isDeleted => {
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
										skillId: "original",
										name: "cursor-original",
										kind: "personal",
										status: "available",
										sharedSkillId: "shared",
										relationship: "source"
									}
								]
							}
						: { skills: [{ skillId: "shared", name: "shared-name", isDeleted, isShared: false }] }
			)
		)
	);
	render(
		<QueryClientProvider client={new QueryClient()}>
			<MemoryRouter>
				<LibraryPage csrfToken="csrf" />
			</MemoryRouter>
		</QueryClientProvider>
	);
	expect(await screen.findByRole("link", { name: /cursor-original.*Only on Laptop/ })).toHaveAttribute(
		"href",
		"/devices/laptop/local/original"
	);
});

it.each([
	["pending", "revision_pending", false],
	["pending", "publishing_local_version", false],
	["pending", "unknown_error", true],
	["failed", "revision_pending", true],
	["conflict", "publishing_local_version", true]
])("filters following Library rows for %s / %s", async (status, errorCode, dirty) => {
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
								observed: [{ skillId: "shared", targetId: "agents", status, errorCode }],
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
										isDeleted: dirty,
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
	expect(await screen.findByRole("link", { name: /foo.*Only on Laptop/ })).toHaveAttribute(
		"href",
		"/devices/laptop/local/local"
	);
	if (dirty) expect(screen.queryByRole("link", { name: /foo.*Shared/ })).not.toBeInTheDocument();
	else expect(screen.getByRole("link", { name: /foo.*Shared/ })).toBeInTheDocument();
	expect(screen.getByRole("link", { name: /system-helper.*Built-in · Codex/ })).toBeInTheDocument();
	if (dirty) expect(screen.getByRole("link", { name: /shared-alias/ })).toHaveAttribute("href", "/skills/shared");
	else expect(screen.queryByText(/shared-alias/)).not.toBeInTheDocument();
	expect(screen.queryByText(/stopped-copy/)).not.toBeInTheDocument();
	await userEvent.selectOptions(screen.getByRole("combobox", { name: "Location" }), "laptop");
	expect(screen.queryByRole("link", { name: /foo.*Shared/ })).not.toBeInTheDocument();
	await userEvent.type(screen.getByRole("searchbox"), "system");
	expect(screen.queryByRole("link", { name: /foo.*Only on Laptop/ })).not.toBeInTheDocument();
	expect(screen.getByRole("link", { name: /Built-in · Codex/ })).toBeInTheDocument();
});
