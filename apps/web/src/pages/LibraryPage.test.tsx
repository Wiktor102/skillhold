import { cleanup, render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { createMemoryRouter, MemoryRouter, RouterProvider } from "react-router-dom";
import { afterEach, expect, it, vi } from "vitest";
import { UnsavedChangesProvider } from "../components/UnsavedChangesProvider";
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
it.each(["laptop", "other", "missing"])("opens the computer from the URL by ID: %s", async deviceId => {
	const other = { ...device, deviceId: "other" };
	vi.stubGlobal(
		"fetch",
		vi.fn(async (url: string) => {
			if (url === "/api/devices") return Response.json({ devices: [device, other], pairings: [] });
			if (url.includes("/deployment")) {
				const name = url.includes("/laptop/") ? "first-helper" : "second-helper";
				return Response.json({
					targets: [],
					desired: [],
					observed: [],
					localSkills: [{ skillId: name, name, kind: "system", status: "available", targetIds: ["codex"] }]
				});
			}
			return Response.json({
				skills: [
					{ skillId: "shared", name: "shared-helper", isShared: true, isDeleted: false, validationStatus: "valid" }
				]
			});
		})
	);
	const router = createMemoryRouter([{ path: "/", element: <LibraryPage /> }], {
		initialEntries: [`/?group=computer&device=${deviceId}&builtins=1`]
	});
	render(
		<QueryClientProvider client={new QueryClient()}>
			<RouterProvider router={router} />
		</QueryClientProvider>
	);
	expect(screen.getByRole("checkbox", { name: "Show built-in skills" })).toBeChecked();
	const computer = screen.getByRole("combobox", { name: "Computer" });
	expect(computer).toHaveValue(deviceId);
	if (deviceId === "missing") {
		expect(await screen.findByText(/This computer is no longer available/)).toBeInTheDocument();
		await userEvent.selectOptions(computer, "");
		expect(await screen.findByRole("link", { name: /shared-helper/ })).toBeInTheDocument();
		return;
	}
	const selected = deviceId === "laptop" ? "first-helper" : "second-helper";
	const unselected = deviceId === "laptop" ? "second-helper" : "first-helper";
	expect(await screen.findByRole("link", { name: new RegExp(selected) })).toHaveAttribute(
		"href",
		`/devices/${deviceId}/local/${selected}`
	);
	expect(screen.getByRole("button", { name: /Laptop/ })).toHaveAttribute("aria-expanded", "true");
	expect(screen.queryByText(new RegExp(`${unselected}|shared-helper`))).not.toBeInTheDocument();
	await userEvent.type(screen.getByRole("searchbox"), "unknown");
	expect(await screen.findByText("No skills on this computer match your search.")).toBeInTheDocument();
	expect(new URLSearchParams(router.state.location.search).get("q")).toBe("unknown");
});

it.each([false, true])("groups shared and computer-specific skills, with built-ins opt-in: %s", async dirty => {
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
	await screen.findByRole("button", { name: /Local/ });
	await userEvent.click(screen.getByRole("button", { name: /Local/ }));
	expect(screen.getByRole("link", { name: /foo.*Computer-specific.*Laptop/ })).toHaveAttribute(
		"href",
		"/devices/laptop/local/local"
	);
	if (dirty) expect(screen.queryByRole("link", { name: /foo.*valid/ })).not.toBeInTheDocument();
	else expect(screen.getByRole("link", { name: /foo.*valid/ })).toHaveAttribute("href", "/skills/shared");
	expect(screen.queryByText(/shared-alias/)).not.toBeInTheDocument();
	expect(screen.queryByRole("link", { name: /system-helper/ })).not.toBeInTheDocument();
	const builtins = screen.getByRole("checkbox", { name: "Show built-in skills" });
	await userEvent.click(builtins);
	expect(await screen.findByRole("link", { name: /system-helper.*Built-in · Codex/ })).toBeVisible();
	await userEvent.click(screen.getByRole("button", { name: /Built-in/ }));
	expect(screen.queryByRole("link", { name: /system-helper/ })).not.toBeInTheDocument();
	expect(screen.queryByText(/stopped-copy/)).not.toBeInTheDocument();
	await userEvent.type(screen.getByRole("searchbox"), "system");
	expect(await screen.findByRole("link", { name: /system-helper.*Built-in · Codex/ })).toBeInTheDocument();
	await userEvent.clear(screen.getByRole("searchbox"));
	expect(screen.queryByRole("link", { name: /system-helper/ })).not.toBeInTheDocument();
	await userEvent.click(builtins);
	await userEvent.click(builtins);
	expect(await screen.findByRole("link", { name: /system-helper.*Built-in · Codex/ })).toBeVisible();
	await userEvent.selectOptions(screen.getByRole("combobox", { name: "Group by" }), "computer");
	expect(screen.getByRole("button", { name: /Laptop/ })).toHaveAttribute("aria-expanded", "false");
	await userEvent.type(screen.getByRole("searchbox"), "system");
	expect(await screen.findByRole("link", { name: /system-helper.*Built-in · Codex/ })).toBeInTheDocument();
	expect(screen.queryByRole("heading", { name: /Shared/ })).not.toBeInTheDocument();
	if (dirty) {
		await userEvent.clear(screen.getByRole("searchbox"));
		await userEvent.selectOptions(screen.getByRole("combobox", { name: "Show" }), "deleted");
		expect(screen.getByRole("link", { name: /foo.*Deleted/ })).toHaveAttribute("href", "/skills/shared");
	}
});

it.each(["active", "stopped", "deleted"])("lists original copies after sharing ends: %s", async state => {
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
						: {
								skills: [
									{
										skillId: "shared",
										name: "shared-name",
										isDeleted: state === "deleted",
										isShared: state !== "stopped",
										validationStatus: "valid"
									}
								]
							}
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
	if (state === "active") {
		expect(await screen.findByRole("link", { name: /shared-name/ })).toHaveAttribute("href", "/skills/shared");
		expect(screen.queryByRole("button", { name: /Local/ })).not.toBeInTheDocument();
		return;
	}
	await screen.findByRole("button", { name: /Local/ });
	await userEvent.click(screen.getByRole("button", { name: /Local/ }));
	expect(screen.getByRole("link", { name: /cursor-original.*Original · Laptop/ })).toHaveAttribute(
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
])("keeps stopped sharing recoverable for %s / %s", async (status, errorCode, dirty) => {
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
										isDeleted: false,
										isShared: false,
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
	await screen.findByRole("button", { name: /Local/ });
	await userEvent.click(screen.getByRole("button", { name: /Local/ }));
	expect(screen.getByRole("link", { name: /foo.*Computer-specific.*Laptop/ })).toHaveAttribute(
		"href",
		"/devices/laptop/local/local"
	);
	const recovery = screen.queryByRole("link", { name: /foo.*Sharing stopped.*Needs attention/ });
	if (dirty) expect(recovery).toHaveAttribute("href", "/skills/shared");
	else expect(recovery).not.toBeInTheDocument();
	expect(screen.queryByText(/shared-alias|stopped-copy/)).not.toBeInTheDocument();
});

it("clears Library filters and returns focus to search while preserving the create draft", async () => {
	vi.stubGlobal(
		"fetch",
		vi.fn(async (url: string) => Response.json(url === "/api/devices" ? { devices: [], pairings: [] } : { skills: [] }))
	);
	const router = createMemoryRouter(
		[
			{
				path: "/",
				element: (
					<UnsavedChangesProvider>
						<LibraryPage />
					</UnsavedChangesProvider>
				)
			}
		],
		{
			initialEntries: ["/?q=helper&group=computer&device=laptop&builtins=1&show=deleted&source=shortcut"]
		}
	);
	render(
		<QueryClientProvider client={new QueryClient()}>
			<RouterProvider router={router} />
		</QueryClientProvider>
	);
	const user = userEvent.setup();
	await user.click(screen.getByRole("button", { name: "Create or import" }));
	const name = screen.getByRole("textbox", { name: "Name" });
	await user.type(name, "draft-skill");
	const search = screen.getByRole("searchbox");
	expect(search).toHaveValue("helper");
	await user.click(screen.getByRole("button", { name: "Clear filters" }));
	expect(router.state.location.search).toBe("?source=shortcut");
	expect(search).toHaveValue("");
	expect(search).toHaveFocus();
	expect(screen.getByRole("combobox", { name: "Group by" })).toHaveValue("type");
	expect(screen.getByRole("combobox", { name: "Show" })).toHaveValue("live");
	expect(screen.getByRole("checkbox", { name: "Show built-in skills" })).not.toBeChecked();
	expect(screen.queryByRole("button", { name: "Clear filters" })).not.toBeInTheDocument();
	expect(name).toHaveValue("draft-skill");
});
