import { cleanup, render, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { MemoryRouter } from "react-router-dom";
import { afterEach, expect, it, vi } from "vitest";
import { SkillDelivery } from "./SkillDelivery";
afterEach(() => {
	cleanup();
	vi.unstubAllGlobals();
	vi.restoreAllMocks();
});

it("opens folders and actions directly from their computer row", async () => {
	const reports = {
		laptop: new Date().toISOString(),
		desktop: "2020-01-01T00:00:00Z",
		spare: null
	};
	const fetchMock = vi.fn(async (url: string, init?: RequestInit) => {
		if (init?.method === "POST") return Response.json({});
		if (url === "/api/devices") {
			return Response.json({
				devices: ["Laptop", "Desktop", "Spare"].map(name => ({
					deviceId: name.toLowerCase(),
					name,
					revokedAt: null,
					state: "online",
					platform: "Linux",
					agentVersion: "1",
					negotiatedProtocol: 1,
					capabilities: [],
					createdAt: "2026-10-15T00:00:00Z",
					lastSeenAt: null
				})),
				pairings: []
			});
		}
		const id = url.split("/")[3] as keyof typeof reports;
		return Response.json({
			targets: [{ targetId: "agents", deploymentRoot: `/fixture/${id}/skills` }],
			desired: [],
			observed: [
				{
					targetId: "agents",
					skillId: "shared",
					allowedActions: ["keep-local"],
					status: id === "laptop" ? "applied" : "offline"
				}
			],
			localSkills: [],
			lastReportedAt: reports[id]
		});
	});
	vi.stubGlobal("fetch", fetchMock);
	render(
		<QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
			<MemoryRouter>
				<SkillDelivery skillId="shared" name="foo" revisionId="shared-base" csrfToken="csrf" />
			</MemoryRouter>
		</QueryClientProvider>
	);
	await screen.findByText("applied", { exact: true });
	const user = userEvent.setup();
	const laptopFolder = screen.getByRole("button", { name: "Skill folders for Laptop" });
	const desktopFolder = screen.getByRole("button", { name: "Skill folders for Desktop" });
	const spareRow = screen.getByText("Spare", { exact: true }).closest("li")!;
	expect(within(laptopFolder.closest("li")!).getByText("Online", { exact: true })).toBeInTheDocument();
	expect(within(desktopFolder.closest("li")!).getByText("Offline", { exact: true })).toBeInTheDocument();
	expect(within(spareRow).getByText("Unknown", { exact: true })).toBeInTheDocument();
	expect(within(spareRow).getByText("Pending delivery check", { exact: true })).toBeInTheDocument();
	await user.hover(laptopFolder);
	expect(laptopFolder).toHaveAttribute("aria-expanded", "true");
	expect(desktopFolder).toHaveAttribute("aria-expanded", "false");
	expect(screen.getByText("/fixture/laptop/skills")).toBeVisible();
	expect(screen.queryByText("/fixture/desktop/skills")).not.toBeInTheDocument();
	await user.unhover(laptopFolder);
	expect(screen.queryByText("/fixture/laptop/skills")).not.toBeInTheDocument();
	await user.tab();
	expect(laptopFolder).toHaveFocus();
	expect(screen.getByText("/fixture/laptop/skills")).toBeVisible();
	await user.keyboard("{Escape}");
	expect(laptopFolder).toHaveFocus();
	expect(screen.queryByText("/fixture/laptop/skills")).not.toBeInTheDocument();
	await user.click(screen.getByRole("button", { name: "Skill actions for Laptop" }));
	expect(screen.queryByText("/fixture/laptop/skills")).not.toBeInTheDocument();
	await user.click(screen.getByRole("button", { name: "Keep a local version on this computer" }));
	const write = fetchMock.mock.calls.find(([, init]) => init?.method === "POST");
	expect(write?.[0]).toBe("/api/devices/laptop/deployment/skills/shared/action");
	expect(JSON.parse(String(write?.[1]?.body))).toMatchObject({ action: "keep-local" });
});

it.each(["shared", "stopped", "deleted"])("guards conflict actions and exact retries for %s skills", async state => {
	const sharingStopped = state === "stopped";
	const isDeleted = state === "deleted";
	const writes: Record<string, unknown>[] = [];
	vi.spyOn(window, "confirm").mockReturnValue(true);
	vi.stubGlobal(
		"fetch",
		vi.fn(async (url: string, init?: RequestInit) => {
			if (init?.method === "POST") {
				writes.push(JSON.parse(String(init.body)));
				if (writes.length === 1) throw new Error("Lost response");
				return Response.json({ operationId: writes[0]?.operationId });
			}
			if (url === "/api/devices")
				return Response.json({
					devices: [
						{
							deviceId: "laptop",
							name: "Laptop",
							state: "online",
							revokedAt: null,
							platform: "Linux",
							agentVersion: "1",
							negotiatedProtocol: 1,
							capabilities: [],
							createdAt: "2026-10-15T00:00:00Z",
							lastSeenAt: null
						}
					],
					pairings: []
				});
			return Response.json({
				targets: [],
				localSkills: [
					{
						skillId: "unrelated",
						name: "foo",
						revisionId: "other-base",
						kind: "personal",
						status: "available",
						location: "/fixture/.claude/skills/foo",
						sharedSkillId: "shared",
						relationship: "source"
					},
					{
						skillId: "local",
						name: "foo",
						revisionId: "local-base",
						kind: "personal",
						status: isDeleted ? "conflict" : "available",
						sharedSkillId: isDeleted ? "shared" : null,
						relationship: isDeleted ? "following" : null
					}
				],
				desired: [{ targetId: "agents", skillId: "shared", operationId: "previous" }],
				observed: [
					{
						targetId: "agents",
						skillId: "shared",
						status: "conflict",
						operationId: "previous",
						needsAttention: true,
						allowedActions: isDeleted
							? ["keep-local", "discard-local"]
							: sharingStopped
								? ["keep-local", "use-shared"]
								: ["keep-local", "use-shared", "use-local-everywhere"],
						localSkillId: "local",
						localRevisionId: "local-base"
					}
				],
				lastReportedAt: new Date().toISOString()
			});
		})
	);
	render(
		<QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
			<MemoryRouter>
				<SkillDelivery
					skillId="shared"
					name="foo"
					revisionId="shared-base"
					csrfToken="csrf"
					sharingStopped={sharingStopped}
					isDeleted={isDeleted}
				/>
			</MemoryRouter>
		</QueryClientProvider>
	);
	await screen.findByText("Needs attention");
	expect(screen.queryByText("/fixture/.claude/skills/foo")).not.toBeInTheDocument();
	expect(screen.queryByText("HOME/.agents/skills")).not.toBeInTheDocument();
	await userEvent.click(screen.getByRole("button", { name: "Skill folders for Laptop" }));
	expect(screen.getByText("/fixture/.claude/skills/foo")).toBeVisible();
	await userEvent.click(screen.getByLabelText("Skill actions for Laptop"));
	expect(screen.getByRole("link", { name: "Read or edit the original on this computer" })).toHaveAttribute(
		"href",
		"/devices/laptop/local/unrelated"
	);
	expect(screen.getByRole("button", { name: "Keep this computer's version" })).toBeInTheDocument();
	if (sharingStopped || isDeleted) {
		expect(
			screen.getByText(isDeleted ? /The shared skill was deleted/ : /Resolve any copies that still need attention/)
		).toBeInTheDocument();
		expect(screen.queryByRole("button", { name: "Use this computer's version everywhere" })).not.toBeInTheDocument();
	} else expect(screen.getByRole("button", { name: "Use this computer's version everywhere" })).toBeInTheDocument();
	await userEvent.click(
		screen.getByRole("button", { name: isDeleted ? "Discard this computer's version" : "Use shared version" })
	);
	await screen.findByRole("alert");
	if (isDeleted) expect(window.confirm).toHaveBeenCalledWith(expect.stringContaining("stays deleted"));
	if (sharingStopped) expect(window.confirm).toHaveBeenCalledWith(expect.stringContaining("Sharing stays stopped"));
	expect(writes[0]).toMatchObject({
		action: isDeleted ? "discard-local" : "use-shared",
		expectedOperationId: "previous",
		expectedSharedRevisionId: "shared-base",
		expectedLocalRevisionId: "local-base",
		localSkillId: "local"
	});
	await userEvent.click(screen.getByRole("button", { name: "Retry same action" }));
	await waitFor(() => expect(writes).toHaveLength(2));
	expect(writes[1]).toEqual(writes[0]);
});

it.each(["revision_pending", "publishing_local_version"])(
	"keeps normal wait %s pending without conflict controls",
	async errorCode => {
		const sharingStopped = false;
		const isDeleted = false;
		const writes: Record<string, unknown>[] = [];
		vi.spyOn(window, "confirm").mockReturnValue(true);
		vi.stubGlobal(
			"fetch",
			vi.fn(async (url: string, init?: RequestInit) => {
				if (init?.method === "POST") {
					writes.push(JSON.parse(String(init.body)));
					if (writes.length === 1) throw new Error("Lost response");
					return Response.json({ operationId: writes[0]?.operationId });
				}
				if (url === "/api/devices")
					return Response.json({
						devices: [
							{
								deviceId: "laptop",
								name: "Laptop",
								state: "online",
								revokedAt: null,
								platform: "Linux",
								agentVersion: "1",
								negotiatedProtocol: 1,
								capabilities: [],
								createdAt: "2026-10-15T00:00:00Z",
								lastSeenAt: null
							}
						],
						pairings: []
					});
				return Response.json({
					targets: [{ targetId: "agents", deploymentRoot: "/fixture/.agents/skills" }],
					localSkills: [
						{
							skillId: "unrelated",
							name: "foo",
							revisionId: "other-base",
							kind: "personal",
							status: "available",
							location: "/fixture/.claude/skills/original-folder",
							sharedSkillId: "shared",
							relationship: "source"
						},
						{
							skillId: "local",
							name: "foo",
							revisionId: "local-base",
							kind: "personal",
							status: isDeleted ? "conflict" : "available",
							sharedSkillId: isDeleted ? "shared" : null,
							relationship: isDeleted ? "following" : null
						}
					],
					desired: [{ targetId: "agents", skillId: "shared", operationId: "previous" }],
					observed: [
						{
							targetId: "agents",
							skillId: "shared",
							status: "pending",
							allowedActions: ["keep-local"],
							needsAttention: false,
							errorCode,
							localSkillId: "local",
							localRevisionId: "local-base"
						}
					],
					lastReportedAt: new Date().toISOString()
				});
			})
		);
		render(
			<QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
				<MemoryRouter>
					<SkillDelivery
						skillId="shared"
						name="foo"
						revisionId="shared-base"
						csrfToken="csrf"
						sharingStopped={sharingStopped}
						isDeleted={isDeleted}
					/>
				</MemoryRouter>
			</QueryClientProvider>
		);
		await screen.findByText("pending");
		expect(screen.queryByText("Needs attention")).not.toBeInTheDocument();
		expect(screen.queryByText(errorCode)).not.toBeInTheDocument();
		await userEvent.hover(screen.getByRole("button", { name: /Delivery details for Laptop/ }));
		expect(screen.getByText(errorCode)).toBeVisible();
		await userEvent.click(screen.getByRole("button", { name: "Skill folders for Laptop" }));
		expect(screen.getByText("/fixture/.agents/skills")).toBeVisible();
		expect(screen.getByText("/fixture/.claude/skills/original-folder")).toBeVisible();
		expect(screen.queryByText("/fixture/.agents/skills/foo")).not.toBeInTheDocument();
		await userEvent.click(screen.getByLabelText("Skill actions for Laptop"));
		expect(screen.getByRole("link", { name: "Read or edit the original on this computer" })).toHaveAttribute(
			"href",
			"/devices/laptop/local/unrelated"
		);
		expect(screen.getByRole("button", { name: "Keep a local version on this computer" })).toBeInTheDocument();
		expect(screen.queryByRole("button", { name: "Use shared version" })).not.toBeInTheDocument();
		expect(screen.queryByRole("button", { name: "Use this computer's version everywhere" })).not.toBeInTheDocument();
	}
);

it.each([
	["pending", "pending"],
	["offline", "Pending delivery check"],
	["conflict", "conflict"],
	["failed", "failed"],
	["local", "Using a computer-specific version"]
])("shows the reported %s outcome for a keep-local request", async (status, label) => {
	const target = { targetId: "agents", skillId: "shared", operationId: "keep" };
	vi.stubGlobal("fetch", async (url: string) =>
		Response.json(
			url === "/api/devices"
				? {
						devices: [
							{
								deviceId: "laptop",
								name: "Laptop",
								revokedAt: null,
								state: "online",
								platform: "Linux",
								agentVersion: "1",
								negotiatedProtocol: 1,
								capabilities: [],
								createdAt: "2026-10-15T00:00:00Z",
								lastSeenAt: null
							}
						],
						pairings: []
					}
				: {
						targets: [],
						desired: [{ ...target, action: "keep-local" }],
						observed: [
							{
								...target,
								status,
								localSkillId: "copy",
								allowedActions: status === "local" ? ["use-shared"] : []
							}
						],
						localSkills: [
							{ skillId: "copy", sharedSkillId: "shared", relationship: "exception", status: "available" }
						],
						lastReportedAt: status === "offline" ? "2020-01-01T00:00:00Z" : new Date().toISOString()
					}
		)
	);
	render(
		<QueryClientProvider client={new QueryClient()}>
			<MemoryRouter>
				<SkillDelivery skillId="shared" name="foo" revisionId="base" csrfToken="csrf" />
			</MemoryRouter>
		</QueryClientProvider>
	);
	await screen.findByText("Laptop");
	expect(screen.getByText(label)).toBeVisible();
	if (status !== "local") expect(screen.queryByText("Using a computer-specific version")).toBeNull();
});
