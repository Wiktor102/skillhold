import "fake-indexeddb/auto";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, render, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { MemoryRouter, Route, Routes, useLocation } from "react-router-dom";
import { afterEach, beforeEach, expect, it, vi } from "vitest";
import { ConflictsRedirect } from "./ConflictsRedirect";
import { SkillPage } from "./SkillPage";
import { readDraft, textFile, writeDraft } from "../editor/files";
import type { SkillFilesEditorProps } from "../components/SkillFilesEditor";

vi.mock("../components/SkillFilesEditor", () => ({
	SkillFilesEditor: ({ files, actions }: SkillFilesEditorProps) => (
		<section aria-label="Skill files">
			{actions}
			<output aria-label="Editor">{atob(files[0]?.contentBase64 ?? "")}</output>
		</section>
	)
}));

type Version = { source: string; text: string | null; operationId?: string; parentRevisionId?: string };
type Write = { path: string; body: Record<string, unknown> };

/** A skill whose shared version is "shared", with "incoming" waiting as the other side of a conflict. */
function mount({
	incoming = { source: "device:laptop", text: "# Skill\nfrom laptop\n" },
	shared = { source: "owner", text: "# Skill\nfrom dashboard\n" },
	conflicted = ["skill"],
	path = "/skills/skill",
	isShared = true,
	failing = { history: false },
	respond
}: {
	incoming?: Version;
	shared?: Version;
	conflicted?: string[];
	path?: string;
	isShared?: boolean;
	failing?: { history: boolean };
	respond?: (attempt: number) => void;
} = {}) {
	const versions: Record<string, Version> = {
		incoming: { parentRevisionId: "first", ...incoming },
		shared: { parentRevisionId: "first", ...shared },
		first: { source: "device:gone", text: "# Skill\n" }
	};
	let current = "shared";
	let open = conflicted;
	const writes: Write[] = [];
	const fetchMock = async (url: string, init?: RequestInit) => {
		if (init?.method === "POST") {
			const body = JSON.parse(String(init.body)) as Record<string, unknown>;
			writes.push({ path: url, body });
			respond?.(writes.length);
			open = [];
			if (url.endsWith("/resolve")) {
				versions.chosen = {
					...versions[body.resolution === 1 ? "incoming" : "shared"]!,
					source: "conflict-resolution"
				};
				current = "chosen";
			}
			return Response.json({
				operationId: body.operationId,
				skillId: "skill",
				revisionId: "chosen",
				outcome: "resolved"
			});
		}
		if (url === "/api/library/conflicts")
			return Response.json({
				conflicts: open.map(skillId => ({
					conflictId: `conflict-${skillId}`,
					skillId,
					canonicalRevisionId: "shared",
					incomingRevisionId: "incoming",
					expectedBaseRevisionId: "first",
					status: "open",
					createdAt: "2026-12-16T08:42:00Z"
				}))
			});
		if (url === "/api/devices")
			return Response.json({
				devices: [
					{
						deviceId: "laptop",
						name: "Laptop",
						platform: "Linux",
						agentVersion: "1",
						state: "approved",
						negotiatedProtocol: 1,
						capabilities: [],
						createdAt: "2026-12-01T00:00:00Z",
						lastSeenAt: null,
						revokedAt: null
					}
				],
				pairings: []
			});
		if (url === "/api/devices/laptop/deployment/")
			return Response.json({
				targets: [],
				desired: [],
				localSkills: [],
				observed: [
					{
						targetId: "agents",
						skillId: "skill",
						operationId: "previous",
						status: "conflict",
						errorCode: "versions_differ",
						needsAttention: open.length > 0,
						allowedActions: versions[current]!.text === null ? ["keep-local", "discard-local"] : ["keep-local"]
					}
				],
				lastReportedAt: new Date().toISOString()
			});
		if (url.includes("/snapshot")) {
			const revisionId = new URL(url, "http://localhost").searchParams.get("revisionId") ?? current;
			const { text } = versions[revisionId]!;
			return Response.json({
				skillId: "skill",
				revisionId,
				name: "skill",
				isTombstone: text === null,
				files: text === null ? [] : [textFile("SKILL.md", text)]
			});
		}
		if (url.endsWith("/history") && failing.history) return Response.json({}, { status: 500 });
		if (url.endsWith("/history"))
			return Response.json({
				skillId: "skill",
				revisions: Object.entries(versions).map(([revisionId, version]) => ({
					revisionId,
					parentRevisionId: version.parentRevisionId ?? null,
					operationId: version.operationId ?? `operation-${revisionId}`,
					name: "skill",
					source: version.source,
					isTombstone: version.text === null,
					createdAt: "2026-12-16T08:42:00Z"
				}))
			});
		return Response.json({
			skill: {
				skillId: "skill",
				revisionId: current,
				name: "skill",
				isShared,
				isDeleted: versions[current]!.text === null
			},
			files: [],
			provenance: null
		});
	};
	vi.stubGlobal("fetch", vi.fn(fetchMock));
	function Address() {
		const { pathname, search } = useLocation();
		return <output aria-label="Address">{pathname + search}</output>;
	}
	render(
		<QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
			<MemoryRouter initialEntries={[path]}>
				<Address />
				<Routes>
					<Route path="/skills/:skillId" element={<SkillPage csrfToken="synthetic-csrf" />} />
					<Route path="/conflicts" element={<ConflictsRedirect />} />
					<Route path="/" element={<h1>Library</h1>} />
				</Routes>
			</MemoryRouter>
		</QueryClientProvider>
	);
	return { writes, user: userEvent.setup() };
}

beforeEach(() => writeDraft("skill", null));
afterEach(() => {
	cleanup();
	vi.restoreAllMocks();
	vi.unstubAllGlobals();
});

it("shows what differs and retries the exact choice after a lost response", async () => {
	const { writes, user } = mount({
		respond: attempt => {
			if (attempt === 1) throw new TypeError("Failed to fetch");
		}
	});
	const panel = await screen.findByRole("region", { name: "Laptop has a different version" });
	expect(await within(panel).findByRole("group", { name: "Shared" })).toHaveTextContent("from dashboard");
	expect(within(panel).getByRole("group", { name: "Laptop" })).toHaveTextContent("from laptop");
	const use = within(panel).getByRole("button", { name: "Use Laptop's version" });
	await waitFor(() => expect(use).toBeEnabled());
	await user.click(use);
	await user.click(await within(panel).findByRole("button", { name: "Retry the same choice" }));
	await screen.findByText(/Laptop's version is now shared/);
	expect(writes).toHaveLength(2);
	expect(writes[1]).toEqual(writes[0]);
	expect(writes[0]).toMatchObject({
		path: "/api/library/conflicts/conflict-skill/resolve",
		body: { resolution: 1, expectedBaseRevisionId: "shared" }
	});
	await waitFor(() => expect(panel).not.toBeInTheDocument());
});

it("blocks every other choice while the outcome of one is unknown", async () => {
	const { user } = mount({
		respond: () => {
			throw new TypeError("Failed to fetch");
		}
	});
	const keep = await screen.findByRole("button", { name: "Keep shared version" });
	await waitFor(() => expect(keep).toBeEnabled());
	await user.click(keep);
	await screen.findByRole("button", { name: "Retry the same choice" });
	await user.click(screen.getByRole("button", { name: "Other options" }));
	for (const name of ["Keep shared version", "Use Laptop's version", /^Keep it only on Laptop/, /^Save it as a new skill/])
		expect(screen.getByRole("button", { name })).toBeDisabled();
});

it("leads from the device's status to the choice", async () => {
	const { user } = mount();
	await screen.findByRole("group", { name: "Laptop" });
	// The panel explains the problem, so the list stays closed until it is asked for.
	const manage = screen.getByRole("button", { name: /Manage devices/ });
	expect(manage).toHaveAttribute("aria-expanded", "false");
	await user.click(manage);
	await user.click(await screen.findByRole("button", { name: "Changed on this device · choose a version" }));
	expect(screen.getByRole("heading", { name: "Laptop has a different version" })).toHaveFocus();
});

it("folds the editor away until it is asked for or the choice is made", async () => {
	const { user } = mount();
	const keep = await screen.findByRole("button", { name: "Keep shared version" });
	expect(screen.queryByRole("status", { name: "Editor" })).not.toBeInTheDocument();
	const toggle = screen.getByRole("button", { name: "Open editor" });
	await user.click(toggle);
	expect(screen.getByRole("status", { name: "Editor" })).toHaveTextContent("from dashboard");
	await user.click(toggle);
	expect(screen.queryByRole("status", { name: "Editor" })).not.toBeInTheDocument();
	await waitFor(() => expect(keep).toBeEnabled());
	await user.click(keep);
	expect(await screen.findByRole("status", { name: "Editor" })).toBeVisible();
	expect(screen.queryByRole("button", { name: "Open editor" })).not.toBeInTheDocument();
});

it("remembers whether versions are compared inline or side by side", async () => {
	const { user } = mount();
	const split = await screen.findByRole("button", { name: "Side by side" });
	expect(split).toHaveAttribute("aria-pressed", "false");
	await user.click(split);
	expect(split).toHaveAttribute("aria-pressed", "true");
	expect(localStorage.getItem("skillhold.comparison-view")).toBe("split");
	await user.click(screen.getByRole("button", { name: "Inline" }));
	expect(split).toHaveAttribute("aria-pressed", "false");
});

it("keeps unrelated unsaved edits when the shared version stays", async () => {
	await writeDraft("skill", {
		version: 1,
		baseRevisionId: "shared",
		name: "skill",
		files: [textFile("SKILL.md", "unsaved")],
		operationId: "unsaved"
	});
	const { user } = mount();
	const keep = await screen.findByRole("button", { name: "Keep shared version" });
	await waitFor(() => expect(keep).toBeEnabled());
	await user.click(keep);
	await screen.findByText(/Kept the shared version/);
	await waitFor(async () => expect((await readDraft("skill"))?.baseRevisionId).toBe("chosen"));
	expect(screen.getByRole("status", { name: "Editor" })).toHaveTextContent("unsaved");
	await waitFor(() => expect(screen.queryByText(/Newer version on the server/)).not.toBeInTheDocument());
});

it("settles the owner's own stale draft without offering device choices", async () => {
	await writeDraft("skill", {
		version: 1,
		baseRevisionId: "first",
		name: "skill",
		files: [textFile("SKILL.md", "mine")],
		operationId: "my-draft"
	});
	const { user } = mount({ incoming: { source: "owner", text: "mine", operationId: "my-draft" } });
	const use = await screen.findByRole("button", { name: "Use your edits" });
	await user.click(screen.getByRole("button", { name: "Other options" }));
	expect(screen.getByRole("button", { name: /^Save them as a new skill/ })).toBeVisible();
	expect(screen.queryByRole("button", { name: /only on/ })).not.toBeInTheDocument();
	expect(screen.queryByText(/Newer version on the server/)).not.toBeInTheDocument();
	await user.click(use);
	await screen.findByText(/Your edits are now shared/);
	await waitFor(async () => expect(await readDraft("skill")).toBeNull());
});

it("asks the device to give up its copy when a deleted skill stays deleted", async () => {
	const confirm = vi.spyOn(window, "confirm").mockReturnValue(false);
	const { writes, user } = mount({ shared: { source: "owner", text: null } });
	const keep = await screen.findByRole("button", { name: "Keep it deleted" });
	await waitFor(() => expect(keep).toBeEnabled());
	await user.click(keep);
	expect(writes).toHaveLength(0);
	confirm.mockReturnValue(true);
	await user.click(keep);
	await waitFor(() => expect(writes).toHaveLength(1));
	expect(writes[0]).toMatchObject({
		path: "/api/devices/laptop/deployment/skills/skill/action",
		body: { action: "discard-local", expectedSharedRevisionId: "shared" }
	});
});

it("offers a retry when the history needed to compare versions fails to load", async () => {
	const failing = { history: true };
	const { user } = mount({ failing });
	const alert = await screen.findByText(/Couldn't load the versions to compare/);
	failing.history = false;
	await user.click(within(alert).getByRole("button", { name: "Retry" }));
	await screen.findByRole("group", { name: "Laptop" });
});

it("asks nothing once sharing has stopped and the other side is the owner's own deletion", async () => {
	mount({ isShared: false, incoming: { source: "owner", text: null } });
	await screen.findByText(/Loading the versions to compare/);
	await waitFor(() => expect(screen.queryByText(/versions to compare/)).not.toBeInTheDocument());
	expect(screen.queryByRole("heading", { name: /You deleted this skill/ })).not.toBeInTheDocument();
});

it("opens a linked version's changes in History and names who made each one", async () => {
	const { user } = mount({ conflicted: [], path: "/skills/skill?revision=incoming" });
	const history = await screen.findByRole("region", { name: "History" });
	expect(await within(history).findByRole("group", { name: "After" })).toHaveTextContent("from laptop");
	const [laptop, you, gone] = within(history).getAllByRole("listitem");
	expect(laptop).toHaveFocus();
	expect(laptop).toHaveTextContent("Laptop");
	expect(you).toHaveTextContent("YouCurrent");
	expect(gone).toHaveTextContent("Removed device");
	expect(within(you!).getByRole("button", { name: /^Restore/ })).toBeDisabled();
	await user.click(within(laptop!).getByRole("button", { name: /^Hide changes/ }));
	expect(within(history).queryByRole("group", { name: "After" })).not.toBeInTheDocument();
});

it("opens the skill normally when the linked version is unknown", async () => {
	mount({ conflicted: [], path: "/skills/skill?revision=unknown" });
	expect(await screen.findByRole("status", { name: "Editor" })).toHaveTextContent("from dashboard");
	expect(screen.queryByRole("region", { name: "History" })).not.toBeInTheDocument();
	expect(screen.queryByRole("alert")).not.toBeInTheDocument();
});

it.each([
	[["skill"], "/skills/skill"],
	[["skill", "other"], "/?filter=attention"],
	[[], "/?filter=attention"]
])("sends the old Conflicts link for %j to %s", async (conflicted, address) => {
	mount({ conflicted, path: "/conflicts" });
	await waitFor(() => expect(screen.getByRole("status", { name: "Address" })).toHaveTextContent(address));
});
