import { cleanup, render, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { createMemoryRouter, RouterProvider } from "react-router-dom";
import { afterEach, expect, it, vi } from "vitest";
import { UnsavedChangesProvider } from "../components/UnsavedChangesProvider";
import { LibraryPage } from "./LibraryPage";

afterEach(() => {
	cleanup();
	vi.unstubAllGlobals();
});

const computer = (deviceId: string, name: string) => ({
	deviceId,
	name,
	platform: "Linux",
	agentVersion: "1",
	state: "online",
	negotiatedProtocol: 1,
	capabilities: [],
	createdAt: "2026-10-15T00:00:00Z",
	lastSeenAt: null,
	revokedAt: null
});
const laptop = computer("laptop", "Laptop");
const workstation = computer("workstation", "Workstation");
const now = () => new Date().toISOString();
type Inventory = { observed?: unknown[]; localSkills?: unknown[]; lastReportedAt?: string | null };
const local = (skillId: string, name: string, extra: Record<string, unknown> = {}) => ({
	skillId,
	name,
	kind: "personal",
	status: "available",
	revisionId: `${skillId}-revision`,
	...extra
});
const delivered = (skillId: string, status = "applied", extra: Record<string, unknown> = {}) => ({
	skillId,
	targetId: "agents",
	operationId: `${skillId}-operation`,
	status,
	appliedRevisionId: `${skillId}-revision`,
	...extra
});
const shared = (skillId: string, name: string, extra: Record<string, unknown> = {}) => ({
	skillId,
	name,
	revisionId: `${skillId}-revision`,
	description: `${name} description`,
	isShared: true,
	isDeleted: false,
	...extra
});

function stubServer({
	devices = [laptop, workstation],
	inventories,
	skills,
	onPost
}: {
	devices?: ReturnType<typeof computer>[];
	inventories: Record<string, Inventory>;
	skills: unknown[] | ((includeDeleted: boolean) => unknown[]);
	onPost?: (url: string, body: unknown) => unknown;
}) {
	const fetchMock = vi.fn(async (url: string, init?: RequestInit) => {
		if (init?.method === "POST") {
			const result = onPost?.(url, JSON.parse(String(init.body)));
			return result instanceof Response ? result : Response.json(result ?? {});
		}
		if (url === "/api/devices") return Response.json({ devices, pairings: [] });
		const device = /\/api\/devices\/([^/]+)\/deployment/.exec(url)?.[1];
		if (device) {
			const inventory = inventories[device] ?? {};
			return Response.json({
				targets: [],
				desired: [],
				observed: inventory.observed ?? [],
				localSkills: inventory.localSkills ?? [],
				lastReportedAt: inventory.lastReportedAt === undefined ? now() : inventory.lastReportedAt
			});
		}
		const includeDeleted = url.includes("includeDeleted=true");
		return Response.json({ skills: typeof skills === "function" ? skills(includeDeleted) : skills });
	});
	vi.stubGlobal("fetch", fetchMock);
	return fetchMock;
}

function renderLibrary(entry = "/", csrfToken: string | null = "csrf") {
	const router = createMemoryRouter(
		[
			{
				path: "/",
				element: (
					<UnsavedChangesProvider>
						<LibraryPage csrfToken={csrfToken} />
					</UnsavedChangesProvider>
				)
			}
		],
		{ initialEntries: [entry] }
	);
	render(
		<QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
			<RouterProvider router={router} />
		</QueryClientProvider>
	);
	return router;
}

const row = async (name: string) => (await screen.findByRole("link", { name })).closest("li")!;
const rowNames = () =>
	screen
		.getAllByRole("listitem")
		.map(item => item.querySelector("strong")?.textContent)
		.filter(Boolean);

it("lists every skill once, sorted by name, with one slot per computer", async () => {
	stubServer({
		inventories: {
			laptop: {
				observed: [delivered("review")],
				localSkills: [
					local("following", "code-review", { sharedSkillId: "review", relationship: "following" }),
					local("sql-laptop", "sql-review"),
					local("retained", "old-copy", { relationship: "alias" })
				]
			},
			workstation: {
				observed: [delivered("review")],
				localSkills: [local("sql-workstation", "sql-review"), local("commit", "commit-message")]
			}
		},
		skills: [shared("review", "code-review")]
	});
	renderLibrary();
	const review = await row("code-review");
	expect(await screen.findByRole("link", { name: "sql-review" })).toBeInTheDocument();
	expect(rowNames()).toEqual(["code-review", "commit-message", "sql-review"]);
	expect(within(review).getByText("code-review description")).toBeInTheDocument();
	expect(within(review).getByRole("link", { name: "code-review" })).toHaveAttribute("href", "/skills/review");
	expect(within(review).getByRole("link", { name: "code-review on Laptop: shared copy, online" })).toHaveAttribute(
		"href",
		"/skills/review#computer-laptop"
	);
	expect(within(review).getByRole("link", { name: /on Workstation: shared copy/ })).toBeInTheDocument();
	expect(within(review).queryByRole("status")).not.toBeInTheDocument();
	expect(within(review).queryByRole("button", { name: /Share/ })).not.toBeInTheDocument();

	const sql = await row("sql-review");
	expect(within(sql).getByText("2 separate copies")).toBeInTheDocument();
	expect(within(sql).getByRole("link", { name: "sql-review on Laptop: copy only on this computer" })).toHaveAttribute(
		"href",
		"/devices/laptop/local/sql-laptop"
	);
	expect(within(sql).getByRole("link", { name: /sql-review on Workstation/ })).toHaveAttribute(
		"href",
		"/devices/workstation/local/sql-workstation"
	);
	expect(within(sql).queryByRole("button", { name: /Share/ })).not.toBeInTheDocument();

	// The Laptop slot stays empty for a Workstation-only skill, so Workstation keeps its column.
	const commit = await row("commit-message");
	const cells = commit.querySelector('[data-cell="secondary"]')!.children;
	expect(cells).toHaveLength(2);
	expect(cells[0]).toHaveAttribute("aria-hidden", "true");
	expect(cells[1]).toHaveAccessibleName("commit-message on Workstation: copy only on this computer");
	expect(within(commit).getByRole("button", { name: "Share commit-message" })).toBeEnabled();
	expect(screen.queryByText(/old-copy/)).not.toBeInTheDocument();
});

it("shows status only for attention, computer-specific copies and pending delivery", async () => {
	stubServer({
		inventories: {
			laptop: {
				observed: [
					delivered("specific", "local"),
					delivered("waiting"),
					delivered("attention", "conflict", { needsAttention: true }),
					delivered("healthy")
				],
				localSkills: [local("exception", "specific", { sharedSkillId: "specific", relationship: "exception" })]
			},
			workstation: {
				lastReportedAt: "2026-01-01T00:00:00Z",
				observed: [
					delivered("specific", "offline"),
					delivered("waiting", "offline", { appliedRevisionId: "older" }),
					delivered("attention", "offline"),
					delivered("healthy", "offline")
				]
			}
		},
		skills: [
			shared("specific", "specific"),
			shared("waiting", "waiting"),
			shared("attention", "attention"),
			shared("healthy", "healthy")
		]
	});
	renderLibrary();
	expect(within(await row("specific")).getByText("Computer-specific copy")).toBeInTheDocument();
	expect(within(await row("waiting")).getByText("Waiting for Workstation")).toBeInTheDocument();
	const attention = await row("attention");
	expect(within(attention).getByText("Needs attention")).toBeInTheDocument();
	expect(within(attention).getByRole("link", { name: /on Laptop: shared copy/ })).toHaveAttribute("data-attention");
	const healthy = await row("healthy");
	expect(healthy.querySelector('[data-cell="end"]')).toBeNull();
	expect(within(healthy).getByRole("link", { name: "healthy on Workstation: shared copy, offline" })).toBeInTheDocument();
	// The computer-specific copy folds into the shared skill instead of appearing as its own row.
	expect(screen.getAllByRole("link", { name: "specific" })).toHaveLength(1);

	const filters = screen.getByRole("group", { name: "Show" });
	expect(within(filters).getByRole("button", { name: /All\s*4/ })).toHaveAttribute("aria-pressed", "true");
	await userEvent.click(within(filters).getByRole("button", { name: /Needs attention\s*1/ }));
	expect(rowNames()).toEqual(["attention"]);
});

it("filters by category and keeps rarely used options in the menu and URL", async () => {
	stubServer({
		inventories: {
			laptop: {
				observed: [delivered("review")],
				localSkills: [
					local("lint", "lint-rules"),
					local("builtin", "system-helper", { kind: "system", targetIds: ["codex"] })
				]
			}
		},
		skills: includeDeleted =>
			includeDeleted
				? [shared("review", "code-review"), shared("gone", "retired-skill", { isDeleted: true })]
				: [shared("review", "code-review")]
	});
	const router = renderLibrary();
	await row("lint-rules");
	const filters = screen.getByRole("group", { name: "Show" });
	await userEvent.click(within(filters).getByRole("button", { name: /Shared\s*1/ }));
	expect(rowNames()).toEqual(["code-review"]);
	await userEvent.click(within(filters).getByRole("button", { name: /On one computer\s*1/ }));
	expect(rowNames()).toEqual(["lint-rules"]);
	expect(new URLSearchParams(router.state.location.search).get("filter")).toBe("local");
	expect(screen.queryByText("system-helper")).not.toBeInTheDocument();

	await userEvent.click(screen.getByRole("button", { name: "More Library options" }));
	await userEvent.click(screen.getByRole("button", { name: "Show built-in skills" }));
	const builtin = await row("system-helper");
	expect(within(builtin).getByText("Built-in · Codex")).toBeInTheDocument();
	expect(within(builtin).queryByRole("button", { name: /Share/ })).not.toBeInTheDocument();
	expect(new URLSearchParams(router.state.location.search).get("builtins")).toBe("1");
	await userEvent.click(screen.getByRole("button", { name: "Remove filter: Built-in skills shown" }));
	expect(screen.queryByText("system-helper")).not.toBeInTheDocument();

	await userEvent.click(screen.getByRole("button", { name: "More Library options" }));
	await userEvent.click(screen.getByRole("button", { name: "Show deleted skills" }));
	expect(await screen.findByRole("link", { name: "retired-skill" })).toHaveAttribute("href", "/skills/gone");
	expect(screen.queryByRole("group", { name: "Show" })).not.toBeInTheDocument();
	expect(new URLSearchParams(router.state.location.search).get("show")).toBe("deleted");
	await userEvent.click(screen.getByRole("button", { name: "More Library options" }));
	expect(screen.getByRole("button", { name: "Show deleted skills" })).toHaveAttribute("aria-pressed", "true");
});

it.each(["laptop", "workstation", "missing"])("keeps Devices links filtered to a computer: %s", async deviceId => {
	stubServer({
		inventories: {
			laptop: { observed: [delivered("review")], localSkills: [local("lint", "lint-rules")] },
			workstation: { localSkills: [local("commit", "commit-message")] }
		},
		skills: [shared("review", "code-review")]
	});
	const router = renderLibrary(`/?group=computer&device=${deviceId}`);
	if (deviceId === "missing") {
		expect(await screen.findByText(/This computer is no longer available/)).toBeInTheDocument();
		await userEvent.click(screen.getByRole("button", { name: "Remove filter: Unavailable computer" }));
		expect(await screen.findByRole("link", { name: "commit-message" })).toBeInTheDocument();
		return;
	}
	const name = deviceId === "laptop" ? "Laptop" : "Workstation";
	expect(await screen.findByRole("button", { name: `Remove filter: On ${name}` })).toBeInTheDocument();
	expect(router.state.location.search).toBe(`?device=${deviceId}`);
	await screen.findByRole("link", { name: deviceId === "laptop" ? "lint-rules" : "commit-message" });
	expect(rowNames()).toEqual(deviceId === "laptop" ? ["code-review", "lint-rules"] : ["commit-message"]);
	await userEvent.type(screen.getByRole("searchbox"), "unknown");
	expect(await screen.findByText(`No skills match your search on ${name}.`)).toBeInTheDocument();
});

it.each(["active", "stopped", "deleted"])("lists original copies after sharing ends: %s", async state => {
	stubServer({
		devices: [laptop],
		inventories: {
			laptop: {
				localSkills: [local("original", "cursor-original", { sharedSkillId: "shared", relationship: "source" })]
			}
		},
		skills: [shared("shared", "shared-name", { isDeleted: state === "deleted", isShared: state !== "stopped" })]
	});
	renderLibrary();
	if (state === "active") {
		expect(await screen.findByRole("link", { name: "shared-name" })).toHaveAttribute("href", "/skills/shared");
		expect(screen.queryByText("cursor-original")).not.toBeInTheDocument();
		return;
	}
	const original = await row("cursor-original");
	expect(within(original).getByRole("link", { name: "cursor-original" })).toHaveAttribute(
		"href",
		"/devices/laptop/local/original"
	);
	// Only a stopped (not deleted) shared skill can be shared again from its original.
	if (state === "stopped") expect(within(original).getByRole("button", { name: /Share/ })).toBeInTheDocument();
	else expect(within(original).queryByRole("button", { name: /Share/ })).not.toBeInTheDocument();
});

it.each([
	["pending", "revision_pending", false],
	["pending", "unknown_error", true],
	["conflict", "publishing_local_version", true]
])("keeps stopped sharing recoverable for %s / %s", async (status, errorCode, dirty) => {
	stubServer({
		devices: [laptop],
		inventories: {
			laptop: {
				observed: [delivered("shared", status, { errorCode, needsAttention: dirty })],
				localSkills: [local("local", "foo", { sharedSkillId: "shared", relationship: "exception" })]
			}
		},
		skills: [shared("shared", "foo", { isShared: false }), shared("stopped", "stopped-copy", { isShared: false })]
	});
	renderLibrary();
	await screen.findByRole("link", { name: /foo on Laptop/ });
	const links = screen.getAllByRole("link", { name: "foo" });
	expect(links).toHaveLength(1);
	expect(screen.queryByText("stopped-copy")).not.toBeInTheDocument();
	if (dirty) {
		expect(links[0]).toHaveAttribute("href", "/skills/shared");
		expect(screen.getByText("Sharing stopped")).toBeInTheDocument();
		expect(screen.getByRole("link", { name: /foo on Laptop: shared copy/ })).toHaveAttribute("data-attention");
	} else {
		expect(links[0]).toHaveAttribute("href", "/devices/laptop/local/local");
		expect(screen.queryByText("Sharing stopped")).not.toBeInTheDocument();
	}
});

it("shares a one-computer skill from its row with the local promote command", async () => {
	let posts = 0;
	let libraryReads = 0;
	let published = false;
	const fetchMock = stubServer({
		inventories: {
			laptop: { localSkills: [local("lint", "lint-rules"), local("notes", "release-notes")] },
			workstation: { lastReportedAt: null, localSkills: [local("commit", "commit-message")] }
		},
		skills: () => {
			// Publication lands a few polls after the device accepted the command.
			if (published && ++libraryReads > 2) return [shared("new-shared", "lint-rules")];
			return [];
		},
		onPost: () => {
			if (++posts === 1) return Response.json({ title: "Device busy" }, { status: 503 });
			published = true;
			return { status: "ok", skillId: "new-shared" };
		}
	});
	renderLibrary();
	const offline = await row("commit-message");
	expect(within(offline).getByRole("button", { name: "Share commit-message" })).toBeDisabled();
	expect(within(offline).getByRole("button", { name: "Share commit-message" })).toHaveAttribute(
		"title",
		"Workstation is offline"
	);
	const share = within(await row("lint-rules")).getByRole("button", { name: "Share lint-rules" });
	await userEvent.click(share);
	expect(await screen.findByRole("alert")).toBeInTheDocument();
	await userEvent.click(share);
	const posted = fetchMock.mock.calls
		.filter(([, init]) => init?.method === "POST")
		.map(([url, init]) => ({ url, body: JSON.parse(String(init!.body)) }));
	expect(posted).toHaveLength(2);
	expect(posted[1].url).toBe("/api/devices/laptop/deployment/local-commands");
	expect(posted[1].body).toMatchObject({ skillId: "lint", action: "promote", expectedRevisionId: "lint-revision" });
	// A retry of the same copy replays the same operation, so a lost response cannot promote twice.
	expect(posted[1].body.operationId).toBe(posted[0].body.operationId);

	expect(await screen.findByText("Sharing…")).toBeInTheDocument();
	expect(within(await row("release-notes")).getByRole("button", { name: "Share release-notes" })).toBeDisabled();
	await waitFor(
		() => expect(screen.getByRole("link", { name: "lint-rules" })).toHaveAttribute("href", "/skills/new-shared"),
		{ timeout: 5_000 }
	);
	expect(screen.queryByText("Sharing…")).not.toBeInTheDocument();
	expect(within(await row("release-notes")).getByRole("button", { name: "Share release-notes" })).toBeEnabled();
});

it("keeps a filtered computer in a named column past four computers", async () => {
	const devices = ["Alpha", "Bravo", "Charlie", "Delta", "Echo"].map(name => computer(name.toLowerCase(), name));
	stubServer({
		devices,
		inventories: { echo: { localSkills: [local("e", "only-echo")] } },
		skills: []
	});
	renderLibrary("/?device=echo");
	const cells = (await row("only-echo")).querySelector('[data-cell="secondary"]')!.children;
	expect(cells).toHaveLength(4);
	expect(cells[2]).toHaveAccessibleName("only-echo on Echo: copy only on this computer");
	expect(cells[3]).toHaveAttribute("aria-hidden", "true");
});

it("marks a shared copy that has not reached its computer yet", async () => {
	stubServer({
		devices: [laptop],
		inventories: { laptop: { observed: [delivered("fresh", "pending", { appliedRevisionId: null })] } },
		skills: [shared("fresh", "fresh-skill")]
	});
	renderLibrary();
	const fresh = await row("fresh-skill");
	expect(
		within(fresh).getByRole("link", { name: "fresh-skill on Laptop: shared copy not delivered yet, online" })
	).toBeInTheDocument();
	expect(within(fresh).getByText("Waiting for Laptop")).toBeInTheDocument();
});

it("clears Library filters and returns focus to search while preserving the create draft", async () => {
	stubServer({ devices: [], inventories: {}, skills: [] });
	const router = renderLibrary(
		"/?q=helper&group=computer&device=laptop&builtins=1&show=deleted&filter=shared&source=shortcut",
		null
	);
	const user = userEvent.setup();
	await user.click(screen.getByRole("button", { name: "New skill" }));
	const name = screen.getByRole("textbox", { name: "Name" });
	await user.type(name, "draft-skill");
	const search = screen.getByRole("searchbox");
	expect(search).toHaveValue("helper");
	await user.click(screen.getByRole("button", { name: "Clear filters" }));
	expect(router.state.location.search).toBe("?source=shortcut");
	expect(search).toHaveValue("");
	expect(search).toHaveFocus();
	expect(screen.queryByRole("button", { name: /Remove filter/ })).not.toBeInTheDocument();
	expect(screen.queryByRole("button", { name: "Clear filters" })).not.toBeInTheDocument();
	expect(name).toHaveValue("draft-skill");
});

it("keeps three named computer columns and counts the rest past four computers", async () => {
	const devices = ["Alpha", "Bravo", "Charlie", "Delta", "Echo"].map(name => computer(name.toLowerCase(), name));
	stubServer({
		devices,
		inventories: {
			alpha: { localSkills: [local("a", "spread")] },
			delta: { localSkills: [local("d", "spread")] },
			echo: { localSkills: [local("e", "spread")] }
		},
		skills: []
	});
	renderLibrary();
	const spread = await row("spread");
	const cells = spread.querySelector('[data-cell="secondary"]')!.children;
	expect(cells).toHaveLength(4);
	expect(cells[0]).toHaveAccessibleName("spread on Alpha: copy only on this computer");
	expect(cells[1]).toHaveAttribute("aria-hidden", "true");
	expect(cells[2]).toHaveAttribute("aria-hidden", "true");
	expect(cells[3]).toHaveTextContent("+2 more: Delta, Echo");
	expect(within(spread).getByText("3 separate copies")).toBeInTheDocument();
});
