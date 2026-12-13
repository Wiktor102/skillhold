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
		path = "/skills/shared",
		post
	}: {
		names?: string[];
		path?: string;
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
	const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
	render(
		<QueryClientProvider client={client}>
			<MemoryRouter initialEntries={[path]}>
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
	return { fetchMock, client };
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
	const { fetchMock } = renderDelivery(
		id => ({
			targets: [{ targetId: "agents", deploymentRoot: `/fixture/${id}/skills` }],
			observed: [{ ...target, allowedActions: ["keep-local"], status: id === "laptop" ? "applied" : "offline" }],
			lastReportedAt: reports[id as keyof typeof reports]
		}),
		{ names: ["Laptop", "Desktop", "Spare"], post: () => result }
	);
	const user = userEvent.setup();
	const manage = await screen.findByRole("button", { name: /Manage computers/ });
	expect(manage).toHaveAttribute("aria-expanded", "false");
	expect(screen.queryByText("Up to date")).toBeNull();
	expect(screen.getByRole("img", { name: "Laptop: Up to date" })).toBeInTheDocument();
	await user.click(manage);
	expect(manage).toHaveAttribute("aria-expanded", "true");
	const laptopFolder = screen.getByRole("button", { name: "Skill folders for Laptop" });
	const desktopFolder = screen.getByRole("button", { name: "Skill folders for Desktop" });
	const spareRow = screen.getByRole("button", { name: "Skill folders for Spare" }).closest("li")!;
	expect(within(laptopFolder.closest("li")!).getByText("Up to date", { exact: true })).toBeInTheDocument();
	expect(within(laptopFolder.closest("li")!).getByText(", online")).toBeInTheDocument();
	expect(
		within(desktopFolder.closest("li")!).getByText("Offline · will update when it reconnects", { exact: true })
	).toBeInTheDocument();
	expect(within(spareRow).getByText(", offline")).toBeInTheDocument();
	await user.hover(laptopFolder);
	expect(laptopFolder).toHaveAttribute("aria-expanded", "true");
	expect(desktopFolder).toHaveAttribute("aria-expanded", "false");
	expect(screen.getByText("/fixture/laptop/skills")).toBeVisible();
	expect(screen.queryByText("/fixture/desktop/skills")).not.toBeInTheDocument();
	await user.unhover(laptopFolder);
	expect(screen.queryByText("/fixture/laptop/skills")).not.toBeInTheDocument();
	laptopFolder.focus();
	await user.keyboard("{Escape}");
	await user.tab({ shift: true });
	await user.tab();
	expect(laptopFolder).toHaveFocus();
	expect(screen.getByText("/fixture/laptop/skills")).toBeVisible();
	await user.keyboard("{Escape}");
	expect(laptopFolder).toHaveFocus();
	expect(screen.queryByText("/fixture/laptop/skills")).not.toBeInTheDocument();
	await user.click(screen.getByRole("button", { name: "Skill actions for Laptop" }));
	expect(screen.queryByText("/fixture/laptop/skills")).not.toBeInTheDocument();
	await user.click(screen.getByRole("button", { name: "Keep a separate version here" }));
	expect(await screen.findByText("Requesting a separate version…")).toBeVisible();
	expect(screen.queryByText("Uses its own version")).toBeNull();
	finish(Response.json({}));
	await waitFor(() => expect(screen.queryByText("Requesting a separate version…")).toBeNull());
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
	// A computer that needs attention opens the list without a click.
	await screen.findByText("Changed on this computer · choose a version");
	expect(screen.getByRole("button", { name: /Manage computers/ })).toHaveAttribute("aria-expanded", "true");
	expect(screen.queryByText("/fixture/.claude/skills/foo")).not.toBeInTheDocument();
	expect(screen.queryByText("HOME/.agents/skills")).not.toBeInTheDocument();
	await userEvent.click(screen.getByRole("button", { name: "Skill folders for Laptop" }));
	expect(screen.getByText("/fixture/.claude/skills/foo")).toBeVisible();
	await userEvent.click(screen.getByLabelText("Skill actions for Laptop"));
	expect(screen.getByRole("link", { name: "Open the original on this computer" })).toHaveAttribute(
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
		screen.getByRole("button", { name: isDeleted ? "Discard this computer's version" : "Use the shared version" })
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
		await userEvent.click(await screen.findByRole("button", { name: /Manage computers/ }));
		await screen.findByText("Waiting for Laptop");
		expect(screen.queryByText(/Needs attention|choose a version/)).not.toBeInTheDocument();
		expect(screen.queryByText(errorCode)).not.toBeInTheDocument();
		await userEvent.hover(screen.getByRole("button", { name: /Details for Laptop/ }));
		expect(screen.getByText(errorCode)).toBeVisible();
		await userEvent.click(screen.getByRole("button", { name: "Skill folders for Laptop" }));
		expect(screen.getByText("/fixture/.agents/skills")).toBeVisible();
		expect(screen.getByText("/fixture/.claude/skills/original-folder")).toBeVisible();
		expect(screen.queryByText("/fixture/.agents/skills/foo")).not.toBeInTheDocument();
		await userEvent.click(screen.getByLabelText("Skill actions for Laptop"));
		expect(screen.getByRole("link", { name: "Open the original on this computer" })).toHaveAttribute(
			"href",
			"/devices/laptop/local/unrelated"
		);
		expect(screen.getByRole("button", { name: "Keep a separate version here" })).toBeInTheDocument();
		expect(screen.queryByRole("button", { name: "Use the shared version" })).not.toBeInTheDocument();
		expect(screen.queryByRole("button", { name: "Use this computer's version everywhere" })).not.toBeInTheDocument();
	}
);

it.each([
	["pending", "Separate version requested"],
	["offline", "Separate version requested"],
	["conflict", "Changed on this computer"],
	["failed", "Couldn't update"],
	["local", "Uses its own version"]
])("shows the reported %s outcome for a keep-local request", async (status, label) => {
	renderDelivery(() => ({
		desired: [{ ...target, action: "keep-local" }],
		observed: [{ ...target, status, localSkillId: "copy", allowedActions: status === "local" ? ["use-shared"] : [] }],
		localSkills: [{ skillId: "copy", sharedSkillId: "shared", relationship: "exception", status: "available" }],
		lastReportedAt: status === "offline" ? "2020-01-01T00:00:00Z" : new Date().toISOString()
	}));
	await userEvent.click(await screen.findByRole("button", { name: /Manage computers/ }));
	expect(await screen.findByText(label)).toBeVisible();
	// A computer keeping its own version shows a dashed chip in the summary.
	expect(screen.getByRole("img", { name: /^Laptop: / })).toHaveAttribute("data-kind", "local");
	if (status !== "local") expect(screen.queryByText("Uses its own version")).toBeNull();
});

it("opens the list when a link targets one computer, and counts computers past four", async () => {
	renderDelivery(() => ({ observed: [{ ...target, status: "applied", appliedRevisionId: "shared-base" }] }), {
		names: ["Alpha", "Bravo", "Charlie", "Delta", "Echo"],
		path: "/skills/shared#computer-delta"
	});
	const row = (await screen.findByRole("button", { name: "Skill folders for Delta" })).closest("li");
	await waitFor(() => expect(row).toHaveFocus());
	expect(screen.getByRole("button", { name: /Manage computers/ })).toHaveAttribute("aria-expanded", "true");
	expect(screen.getAllByRole("img", { name: /: Up to date$/ })).toHaveLength(3);
	expect(screen.getByRole("img", { name: "2 more computers" })).toHaveTextContent("+2");
});

it("reopens a closed list when a computer newly needs attention", async () => {
	let status = "applied";
	const { client } = renderDelivery(() => ({
		observed: [{ ...target, status, needsAttention: status === "conflict", appliedRevisionId: "shared-base" }]
	}));
	const manage = await screen.findByRole("button", { name: /Manage computers/ });
	await screen.findByRole("img", { name: "Laptop: Up to date" });
	await userEvent.click(manage);
	await userEvent.click(manage);
	expect(manage).toHaveAttribute("aria-expanded", "false");
	status = "conflict";
	await client.refetchQueries();
	await screen.findByText("Changed on this computer · choose a version");
	expect(manage).toHaveAttribute("aria-expanded", "true");
	// Closing it again is respected while the same problem remains.
	await userEvent.click(manage);
	await client.refetchQueries();
	expect(manage).toHaveAttribute("aria-expanded", "false");
});
