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

const target = { targetId: "agents", skillId: "shared", operationId: "previous" };
const original = {
	skillId: "unrelated",
	sharedSkillId: "shared",
	relationship: "source",
	location: "/fixture/.claude/skills/foo"
};

function renderDelivery(
	deployment: (id: string) => object,
	{
		names = ["Laptop"],
		sharingStopped = false,
		isDeleted = false,
		post
	}: {
		names?: string[];
		sharingStopped?: boolean;
		isDeleted?: boolean;
		post?: (init: RequestInit) => Response | Promise<Response>;
	} = {}
) {
	const devices = names.map(name => ({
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
	}));
	const fetchMock = vi.fn(async (url: string, init?: RequestInit) => {
		if (init?.method === "POST") return post?.(init) ?? Response.json({});
		if (url === "/api/devices") return Response.json({ devices, pairings: [] });
		return Response.json({
			targets: [],
			desired: [target],
			localSkills: [],
			lastReportedAt: new Date().toISOString(),
			...deployment(url.split("/")[3])
		});
	});
	vi.stubGlobal("fetch", fetchMock);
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
	return fetchMock;
}

it("opens folders and actions directly from their computer row", async () => {
	const reports = {
		laptop: new Date().toISOString(),
		desktop: "2020-01-01T00:00:00Z",
		spare: null
	};
	let finish!: (response: Response) => void;
	const result = new Promise<Response>(resolve => {
		finish = resolve;
	});
	const fetchMock = renderDelivery(
		id => ({
			targets: [{ targetId: "agents", deploymentRoot: `/fixture/${id}/skills` }],
			observed: [{ ...target, allowedActions: ["keep-local"], status: id === "laptop" ? "applied" : "offline" }],
			lastReportedAt: reports[id as keyof typeof reports]
		}),
		{ names: ["Laptop", "Desktop", "Spare"], post: () => result }
	);
	await screen.findByText("Applied", { exact: true });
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
	expect(await screen.findByText("Requesting Keep local…")).toBeVisible();
	expect(screen.queryByText("Using a computer-specific version")).toBeNull();
	finish(Response.json({}));
	await waitFor(() => expect(screen.queryByText("Requesting Keep local…")).toBeNull());
	const write = fetchMock.mock.calls.find(([, init]) => init?.method === "POST");
	expect(write?.[0]).toBe("/api/devices/laptop/deployment/skills/shared/action");
	expect(JSON.parse(String(write?.[1]?.body))).toMatchObject({ action: "keep-local" });
});

it.each(["shared", "stopped", "deleted"])("guards conflict actions and exact retries for %s skills", async state => {
	const sharingStopped = state === "stopped";
	const isDeleted = state === "deleted";
	const writes: Record<string, unknown>[] = [];
	vi.spyOn(window, "confirm").mockReturnValue(true);
	const allowedActions = isDeleted
		? ["keep-local", "discard-local"]
		: sharingStopped
			? ["keep-local", "use-shared"]
			: ["keep-local", "use-shared", "use-local-everywhere"];
	renderDelivery(
		() => ({
			localSkills: [original],
			observed: [
				{
					...target,
					status: "conflict",
					needsAttention: true,
					allowedActions,
					localSkillId: "local",
					localRevisionId: "local-base"
				}
			]
		}),
		{
			sharingStopped,
			isDeleted,
			post(init) {
				writes.push(JSON.parse(String(init.body)));
				if (writes.length === 1) throw new Error("Lost response");
				return Response.json({ operationId: writes[0]?.operationId });
			}
		}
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
		renderDelivery(() => ({
			targets: [{ targetId: "agents", deploymentRoot: "/fixture/.agents/skills" }],
			localSkills: [{ ...original, location: "/fixture/.claude/skills/original-folder" }],
			observed: [{ ...target, status: "pending", errorCode, needsAttention: false, allowedActions: ["keep-local"] }]
		}));
		await screen.findByText("Pending");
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
	["pending", "Pending"],
	["offline", "Pending delivery check"],
	["conflict", "Conflict"],
	["failed", "Failed"],
	["local", "Using a computer-specific version"]
])("shows the reported %s outcome for a keep-local request", async (status, label) => {
	renderDelivery(() => ({
		desired: [{ ...target, action: "keep-local" }],
		observed: [{ ...target, status, localSkillId: "copy", allowedActions: status === "local" ? ["use-shared"] : [] }],
		localSkills: [{ skillId: "copy", sharedSkillId: "shared", relationship: "exception", status: "available" }],
		lastReportedAt: status === "offline" ? "2020-01-01T00:00:00Z" : new Date().toISOString()
	}));
	expect(await screen.findByText(label)).toBeVisible();
	if (status === "pending" || status === "offline") expect(screen.getByText("Keep local requested")).toBeVisible();
	if (status !== "local") expect(screen.queryByText("Using a computer-specific version")).toBeNull();
});
