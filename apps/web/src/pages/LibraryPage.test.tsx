import { cleanup, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { createMemoryRouter, RouterProvider } from "react-router-dom";
import { afterEach, expect, it, vi } from "vitest";
import { refreshResources } from "../api/queries";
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
type Inventory = { observed?: unknown[]; desired?: unknown[]; localSkills?: unknown[]; lastReportedAt?: string | null };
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
	conflicts = () => [],
	onPost
}: {
	devices?: ReturnType<typeof computer>[];
	inventories: Record<string, Inventory>;
	skills: unknown[] | ((includeDeleted: boolean) => unknown[]);
	/** The skills with an open conflict, or a failed response. */
	conflicts?: () => string[] | Response;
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
				desired: inventory.desired ?? [],
				observed: inventory.observed ?? [],
				localSkills: inventory.localSkills ?? [],
				lastReportedAt: inventory.lastReportedAt === undefined ? now() : inventory.lastReportedAt
			});
		}
		if (url === "/api/library/conflicts") {
			const open = conflicts();
			if (open instanceof Response) return open;
			return Response.json({ conflicts: open.map(skillId => ({ conflictId: `conflict-${skillId}`, skillId })) });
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
	const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
	render(
		<QueryClientProvider client={client}>
			<RouterProvider router={router} />
		</QueryClientProvider>
	);
	return Object.assign(router, { client });
}

// Finds the row by its title, which is only a link when it opens a single skill.
const row = async (name: string) => (await screen.findByText(name, { selector: "strong, strong > a" })).closest("li")!;
const copyLinks = async (item: HTMLElement) => {
	await userEvent.click(within(item).getByRole("button", { name: /^Copies of / }));
	const cell = item.querySelector<HTMLElement>('[data-cell="action"]')!;
	return within(cell)
		.getAllByRole("link")
		.map(link => [link.textContent?.trim(), link.getAttribute("href")]);
};
const where = (item: HTMLElement) => item.querySelector('[data-cell="secondary"] > *')!;
const rowNames = () =>
	screen
		.getAllByRole("listitem")
		.map(item => item.querySelector("strong")?.textContent)
		.filter(Boolean);

it("lists every skill once, sorted by name, with where it lives", async () => {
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
	await row("sql-review");
	expect(rowNames()).toEqual(["code-review", "commit-message", "sql-review"]);
	expect(within(review).getByText("code-review description")).toBeInTheDocument();
	expect(within(review).getByRole("link", { name: "code-review" })).toHaveAttribute("href", "/skills/review");
	expect(where(review)).toHaveTextContent("All devices");
	expect(where(review)).toHaveAttribute("title", "Laptop, Workstation");
	expect(within(review).queryByRole("status")).not.toBeInTheDocument();
	expect(within(review).queryByRole("button", { name: /Share/ })).not.toBeInTheDocument();

	const sql = await row("sql-review");
	expect(within(sql).getByText("2 separate copies")).toBeInTheDocument();
	expect(where(sql)).toHaveTextContent("Laptop, Workstation");
	expect(within(sql).getByRole("link", { name: "sql-review on Laptop" })).toHaveAttribute(
		"href",
		"/devices/laptop/local/sql-laptop"
	);
	expect(within(sql).getByRole("link", { name: "sql-review on Workstation" })).toHaveAttribute(
		"href",
		"/devices/workstation/local/sql-workstation"
	);
	expect(within(sql).queryByRole("button", { name: /Share/ })).not.toBeInTheDocument();

	const commit = await row("commit-message");
	expect(where(commit)).toHaveTextContent("Only Workstation");
	expect(within(commit).getByRole("link", { name: "commit-message on Workstation" })).toHaveAttribute(
		"href",
		"/devices/workstation/local/commit"
	);
	expect(within(commit).getByRole("button", { name: "Share commit-message" })).toBeEnabled();
	expect(screen.queryByText(/old-copy/)).not.toBeInTheDocument();
});

it("shows status only for attention, device-specific copies and pending delivery", async () => {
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
	expect(within(await row("specific")).getByText("Device-specific copy")).toBeInTheDocument();
	expect(within(await row("waiting")).getByText("Waiting for Workstation")).toBeInTheDocument();
	const attention = await row("attention");
	expect(within(attention).getByText("Needs attention")).toBeInTheDocument();
	const healthy = await row("healthy");
	expect(healthy.querySelector('[data-cell="end"]')).toBeNull();
	// An offline device still holds the shared copy.
	expect(where(healthy)).toHaveTextContent("All devices");
	// The device-specific copy folds into the shared skill instead of appearing as its own row.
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
	await userEvent.click(within(filters).getByRole("button", { name: /On one device\s*1/ }));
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

it.each(["laptop", "workstation", "missing"])("keeps Devices links filtered to a device: %s", async deviceId => {
	stubServer({
		inventories: {
			laptop: { observed: [delivered("review")], localSkills: [local("lint", "lint-rules")] },
			workstation: { localSkills: [local("commit", "commit-message")] }
		},
		skills: [shared("review", "code-review")]
	});
	const router = renderLibrary(`/?group=computer&device=${deviceId}`);
	if (deviceId === "missing") {
		expect(await screen.findByText(/This device is no longer available/)).toBeInTheDocument();
		await userEvent.click(screen.getByRole("button", { name: "Remove filter: Unavailable device" }));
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
	if (dirty) await screen.findByText("Sharing stopped");
	else await screen.findByRole("link", { name: "foo on Laptop" });
	const links = screen.getAllByRole("link", { name: "foo" });
	expect(links).toHaveLength(1);
	expect(screen.queryByText("stopped-copy")).not.toBeInTheDocument();
	if (dirty) {
		expect(links[0]).toHaveAttribute("href", "/skills/shared");
		expect(where(links[0].closest("li")!)).toHaveTextContent("Laptop");
	} else {
		expect(links[0]).toHaveAttribute("href", "/devices/laptop/local/local");
		expect(screen.queryByText("Sharing stopped")).not.toBeInTheDocument();
	}
});

// What a device reports for a deleted skill: unsent edits, or the outcome of keeping or discarding them.
const deletion = {
	edited: (skillId = "gone", name = "retired"): Inventory => ({
		observed: [delivered(skillId, "conflict", { errorCode: "versions_differ", needsAttention: true })],
		localSkills: [local("copy", name, { sharedSkillId: skillId, relationship: "following" })]
	}),
	requested: (action: string): Inventory => ({
		desired: [{ skillId: "gone", targetId: "agents", operationId: "gone-operation", action }],
		observed: [delivered("gone", "pending", { needsAttention: false })],
		localSkills: [local("copy", "retired", { sharedSkillId: "gone", relationship: "following" })]
	}),
	kept: (): Inventory => ({
		desired: [{ skillId: "gone", targetId: "agents", operationId: "gone-operation", action: "keep-local" }],
		observed: [delivered("gone", "local", { needsAttention: false })],
		localSkills: [local("copy", "retired", { sharedSkillId: "gone", relationship: "exception" })]
	}),
	// The companion remembers a discarded copy as missing once it no longer belongs to the shared skill.
	discarded: (): Inventory => ({
		desired: [{ skillId: "gone", targetId: "agents", operationId: "gone-operation", action: "discard-local" }],
		observed: [delivered("gone", "disabled", { needsAttention: false })],
		localSkills: [local("copy", "retired", { status: "missing" })]
	}),
	clean: (): Inventory => ({ observed: [delivered("gone", "disabled", { needsAttention: false })] })
};
const gone = shared("gone", "retired", { isDeleted: true });
const chip = (name: string) =>
	within(screen.getByRole("group", { name: "Show" }))
		.getByRole("button", { name: new RegExp(`^${name}`) })
		.textContent!.replace(name, "");
const statuses = () =>
	screen
		.getAllByRole("listitem")
		.map(item => [item.querySelector("strong")!.textContent, item.querySelector('[data-cell="end"]')?.textContent]);

it("lists a deleted skill with unsent edits by default and under Needs attention", async () => {
	stubServer({
		inventories: {
			laptop: deletion.edited(),
			workstation: { ...deletion.clean(), localSkills: [local("notes", "notes")] }
		},
		skills: [shared("active", "active"), gone, shared("ordinary", "ordinary-deletion", { isDeleted: true })]
	});
	const router = renderLibrary();
	const item = await row("retired");
	expect(within(item).getByText("Deleted · Unsynced changes on Laptop")).toBeInTheDocument();
	expect(within(item).getByRole("link", { name: "retired" })).toHaveAttribute("href", "/skills/gone");
	expect(where(item)).toHaveTextContent("Laptop");
	// The conflicting copy is part of the deleted row, and the skill deleted everywhere stays hidden.
	expect(rowNames()).toEqual(["active", "notes", "retired"]);
	expect(["All", "Shared", "On one device", "Needs attention"].map(chip)).toEqual(["3", "1", "1", "1"]);
	await userEvent.click(screen.getByRole("button", { name: /^Needs attention/ }));
	expect(rowNames()).toEqual(["retired"]);

	await router.navigate("/?q=RETIRED");
	await waitFor(() => expect(rowNames()).toEqual(["retired"]));
	await router.navigate("/?device=laptop");
	await waitFor(() => expect(rowNames()).toEqual(["retired"]));
	// The device that removed its copy has nothing to settle.
	await router.navigate("/?device=workstation");
	await waitFor(() => expect(rowNames()).toEqual(["notes"]));
	expect(chip("Needs attention")).toBe("0");

	await router.navigate("/?show=deleted");
	await waitFor(() => expect(rowNames()).toEqual(["ordinary-deletion", "retired"]));
	expect(statuses()).toEqual([
		["ordinary-deletion", undefined],
		["retired", "Deleted · Unsynced changes on Laptop"]
	]);
});

const edits = "Deleted · Unsynced changes on";
it.each([
	["both edited", deletion.edited(), deletion.edited(), `${edits} 2 devices`, "Laptop, Workstation"],
	[
		"one keep requested",
		deletion.requested("keep-local"),
		deletion.edited(),
		`${edits} Workstation`,
		"Laptop, Workstation"
	],
	["one kept", deletion.kept(), deletion.edited(), `${edits} Workstation`, "Workstation"],
	["one discarded", deletion.discarded(), deletion.edited(), `${edits} Workstation`, "Workstation"],
	[
		"last discard requested",
		deletion.kept(),
		deletion.requested("discard-local"),
		"Deleted · Waiting for Workstation",
		"Workstation"
	],
	["kept and discarded", deletion.kept(), deletion.discarded(), null, null],
	["both discarded", deletion.discarded(), deletion.discarded(), null, null],
	["deleted without edits", deletion.clean(), deletion.clean(), null, null]
])("keeps a deleted skill listed until its last device is settled: %s", async (_, first, second, status, devices) => {
	stubServer({
		inventories: {
			laptop: { ...first, localSkills: [...(first.localSkills ?? []), local("notes", "notes")] },
			workstation: second
		},
		skills: [gone]
	});
	const router = renderLibrary();
	await row("notes");
	await waitFor(() => expect(screen.queryByText("Loading device skills…")).not.toBeInTheDocument());
	const keptCopy = first.localSkills?.some(item => (item as { relationship?: string }).relationship === "exception");
	const expected = [status && ["retired", status], keptCopy && ["retired", undefined]].filter(Boolean);
	await waitFor(() => expect(statuses()).toEqual([["notes", undefined], ...expected]));
	expect(chip("Needs attention")).toBe(status ? "1" : "0");
	// A kept copy is its own skill on one device, never part of the deleted one.
	expect(chip("On one device")).toBe(keptCopy ? "2" : "1");
	if (keptCopy)
		expect(screen.getByRole("link", { name: "retired on Laptop" })).toHaveAttribute(
			"href",
			"/devices/laptop/local/copy"
		);
	if (devices)
		expect(where(screen.getAllByRole("link", { name: "retired" })[0].closest("li")!)).toHaveTextContent(devices);

	await router.navigate("/?show=deleted");
	await waitFor(() => expect(statuses()).toEqual([["retired", status ?? undefined]]));
});

it("only claims unsynced changes when the device reported them", async () => {
	const offline = deletion.edited("offline", "offline");
	stubServer({
		devices: [laptop],
		inventories: {
			laptop: {
				observed: [
					{ ...(offline.observed![0] as object), status: "offline" },
					delivered("failed", "failed", { errorCode: "delivery_unavailable", needsAttention: true }),
					// Edits kept before the deletion, later made unreadable: a problem with the local copy alone.
					delivered("kept", "local", { needsAttention: true })
				],
				localSkills: [
					...offline.localSkills!,
					local("exception", "kept", { sharedSkillId: "kept", relationship: "exception", status: "invalid" })
				]
			}
		},
		skills: ["offline", "failed", "kept"].map(id => shared(id, id, { isDeleted: true }))
	});
	renderLibrary();
	await row("offline");
	expect(statuses()).toEqual([
		["failed", "Deleted · Needs attention on Laptop"],
		["kept", "Needs attention"],
		["offline", "Deleted · Unsynced changes on Laptop"]
	]);
	expect(screen.getByRole("link", { name: "kept" })).toHaveAttribute("href", "/devices/laptop/local/exception");
});

it("keeps a deleted skill apart from a new shared skill with its name", async () => {
	stubServer({
		inventories: {
			laptop: deletion.edited(),
			workstation: { observed: [delivered("new")], localSkills: [local("separate", "retired")] }
		},
		skills: [gone, shared("new", "retired")]
	});
	renderLibrary();
	await screen.findByText("Separate copy on Workstation");
	expect(statuses()).toEqual([
		["retired", "Deleted · Unsynced changes on Laptop"],
		["retired", "Separate copy on Workstation"]
	]);
	expect(screen.getAllByRole("link", { name: "retired" }).map(link => link.getAttribute("href"))).toEqual([
		"/skills/gone",
		"/skills/new"
	]);
});

it("marks a skill with an open conflict that no device reports, until it is settled", async () => {
	let open = ["draft", "both"];
	stubServer({
		devices: [laptop],
		inventories: {
			laptop: {
				observed: [
					delivered("draft"),
					delivered("both", "conflict", { errorCode: "versions_differ", needsAttention: true }),
					delivered("healthy")
				]
			}
		},
		skills: [shared("draft", "draft"), shared("both", "both"), shared("healthy", "healthy")],
		conflicts: () => open
	});
	const { client } = renderLibrary();
	expect(await within(await row("draft")).findByText("Needs attention")).toBeInTheDocument();
	await waitFor(() =>
		expect(statuses()).toEqual([
			["both", "Needs attention"],
			["draft", "Needs attention"],
			["healthy", undefined]
		])
	);
	// A conflict its device also reports counts once.
	expect(chip("Needs attention")).toBe("2");
	await userEvent.click(screen.getByRole("button", { name: /^Needs attention/ }));
	expect(rowNames()).toEqual(["both", "draft"]);

	// What the skill page does after a choice, and what a live update does for a choice made elsewhere.
	open = ["both"];
	await refreshResources(client, "conflicts");
	await waitFor(() => expect(rowNames()).toEqual(["both"]));
	expect(chip("Needs attention")).toBe("1");
});

it("lists a deleted skill until the conflict from an outdated draft is settled", async () => {
	let open = ["gone"];
	stubServer({
		devices: [],
		inventories: {},
		skills: [gone, shared("ordinary", "ordinary-deletion", { isDeleted: true })],
		conflicts: () => open
	});
	const router = renderLibrary();
	const item = await row("retired");
	expect(statuses()).toEqual([["retired", "Deleted · Needs attention"]]);
	expect(within(item).getByRole("link", { name: "retired" })).toHaveAttribute("href", "/skills/gone");
	// No device is involved, so the row makes no claim about where the skill is.
	expect(item.querySelector('[data-cell="secondary"]')).toBeNull();
	expect(chip("Needs attention")).toBe("1");
	expect(screen.getByRole("button", { name: "New skill" })).toBeInTheDocument();

	open = [];
	await refreshResources(router.client, "conflicts");
	expect(await screen.findByText("No skills yet")).toBeInTheDocument();
	await router.navigate("/?show=deleted");
	await waitFor(() =>
		expect(statuses()).toEqual([
			["ordinary-deletion", undefined],
			["retired", undefined]
		])
	);
});

it.each([
	["edited", "Deleted · Unsynced changes on Laptop"],
	// The device only has to finish, but the draft still needs a choice.
	["requested", "Deleted · Needs attention"]
] as const)("names what a deleted skill with a conflict needs first: device %s", async (state, status) => {
	stubServer({
		devices: [laptop],
		inventories: { laptop: state === "edited" ? deletion.edited() : deletion.requested("keep-local") },
		skills: [gone],
		conflicts: () => ["gone"]
	});
	renderLibrary();
	await waitFor(() => expect(statuses()).toEqual([["retired", status]]));
	expect(chip("Needs attention")).toBe("1");
});

it("keeps a skill hidden after sharing stopped when only a draft conflict is left", async () => {
	stubServer({
		devices: [],
		inventories: {},
		skills: [shared("stopped", "stopped", { isShared: false }), shared("draft", "draft")],
		conflicts: () => ["stopped", "draft"]
	});
	renderLibrary();
	await waitFor(async () => expect(within(await row("draft")).getByText("Needs attention")).toBeInTheDocument());
	expect(rowNames()).toEqual(["draft"]);
	expect(chip("Needs attention")).toBe("1");
});

it("offers a retry when conflicts fail to load", async () => {
	let failing = true;
	stubServer({
		devices: [],
		inventories: {},
		skills: [shared("draft", "draft")],
		conflicts: () => (failing ? Response.json({}, { status: 500 }) : ["draft"])
	});
	renderLibrary();
	const alert = await screen.findByRole("alert");
	expect(alert).toHaveTextContent("Couldn't check for conflicting versions.");
	expect(await row("draft")).toBeInTheDocument();
	failing = false;
	await userEvent.click(within(alert).getByRole("button", { name: "Retry conflicts" }));
	expect(await screen.findByText("Needs attention", { selector: "li *" })).toBeInTheDocument();
	expect(screen.queryByRole("alert")).not.toBeInTheDocument();
});

it("shares a one-device skill from its row with the local promote command", async () => {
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

it("summarizes where a skill lives however many devices there are", async () => {
	const names = ["Alpha", "Bravo", "Charlie", "Delta", "Echo", "Foxtrot", "Golf", "Hotel", "India", "Juliet"];
	const devices = names.map(name => computer(name.toLowerCase(), name));
	const inventories: Record<string, Inventory> = {};
	devices.forEach(({ deviceId }, index) => {
		inventories[deviceId] = {
			observed: [delivered("everywhere"), ...(index < 6 ? [delivered("some")] : [])],
			localSkills: index < 3 ? [local(`spread-${deviceId}`, "spread")] : []
		};
	});
	inventories.juliet.localSkills = [local("j", "only-juliet")];
	stubServer({ devices, inventories, skills: [shared("everywhere", "everywhere"), shared("some", "some")] });
	const router = renderLibrary();
	expect(where(await row("everywhere"))).toHaveTextContent("All devices");
	const some = await row("some");
	expect(where(some)).toHaveTextContent("6 of 10 devices");
	expect(where(some)).toHaveAttribute("title", "Alpha, Bravo, Charlie, Delta, Echo, Foxtrot");
	const spread = await row("spread");
	expect(where(spread)).toHaveTextContent("3 devices");
	expect(within(spread).getByText("3 separate copies")).toBeInTheDocument();
	expect(within(some).queryByRole("button", { name: /Copies/ })).not.toBeInTheDocument();

	// The device filter from Devices still finds a device far down the list.
	await router.navigate("/?device=juliet");
	await waitFor(() => expect(rowNames()).toEqual(["everywhere", "only-juliet"]));
	expect(where(await row("only-juliet"))).toHaveTextContent("Only Juliet");
});

it.each(["?device=workstation", "?group=computer&device=workstation"])(
	"opens the filtered device's copy of a skill on three devices: %s",
	async entry => {
		stubServer({
			devices: [laptop, computer("studio", "Studio"), workstation],
			inventories: {
				laptop: { localSkills: [local("review-laptop", "review")] },
				studio: { localSkills: [local("review-studio", "review")] },
				workstation: { localSkills: [local("review-workstation", "review")] }
			},
			skills: []
		});
		const router = renderLibrary(`/${entry}`);
		const everyCopy = [
			["Laptop", "/devices/laptop/local/review-laptop"],
			["Studio", "/devices/studio/local/review-studio"],
			["Workstation", "/devices/workstation/local/review-workstation"]
		];
		await screen.findByRole("button", { name: "Remove filter: On Workstation" });
		const filtered = await row("review");
		expect(await within(filtered).findByText("3 separate copies")).toBeInTheDocument();
		expect(within(filtered).getByRole("link", { name: "review" })).toHaveAttribute(
			"href",
			"/devices/workstation/local/review-workstation"
		);
		expect(await copyLinks(filtered)).toEqual(everyCopy);
		await userEvent.keyboard("{Escape}");

		// Without the filter no copy is the obvious one, so the name opens none and the menu offers all three.
		await router.navigate("/");
		await waitFor(() => expect(screen.queryByRole("link", { name: "review" })).not.toBeInTheDocument());
		const unfiltered = await row("review");
		expect(await copyLinks(unfiltered)).toEqual(everyCopy);
		expect(within(unfiltered).queryByRole("button", { name: /^Share/ })).not.toBeInTheDocument();
	}
);

it("keeps same-name copies in different folders of one device apart", async () => {
	const claude = local("claude-review", "review", { location: "/home/synthetic/.claude/skills/review" });
	const codex = local("codex-review", "review", { location: "/home/synthetic/.codex/skills/review" });
	stubServer({
		inventories: { laptop: { localSkills: [claude, codex] }, workstation: {} },
		skills: []
	});
	const router = renderLibrary();
	const check = async () => {
		const review = await row("review");
		expect(where(review)).toHaveTextContent(/^Only Laptop$/);
		const status = within(review).getByText("2 separate copies");
		expect(status.closest("[title]")).toHaveAttribute(
			"title",
			"Separate skills with the same name: Laptop (/home/synthetic/.claude/skills/review), Laptop (/home/synthetic/.codex/skills/review)"
		);
		// Neither copy can be opened or shared by accident.
		expect(within(review).queryByRole("link")).not.toBeInTheDocument();
		expect(within(review).queryByRole("button", { name: /^Share/ })).not.toBeInTheDocument();
		expect(await copyLinks(review)).toEqual([
			["Laptop /home/synthetic/.claude/skills/review", "/devices/laptop/local/claude-review"],
			["Laptop /home/synthetic/.codex/skills/review", "/devices/laptop/local/codex-review"]
		]);
		await userEvent.keyboard("{Escape}");
	};
	await check();
	await router.navigate("/?device=laptop");
	await screen.findByRole("button", { name: "Remove filter: On Laptop" });
	await check();
});

it("keeps separate copies reachable when a shared skill has the same name", async () => {
	stubServer({
		inventories: {
			laptop: {
				observed: [delivered("review")],
				localSkills: [
					local("following", "review", { sharedSkillId: "review", relationship: "following" }),
					local("claude-review", "review", { location: "/home/synthetic/.claude/skills/review" }),
					local("codex-review", "review", {
						location: "/home/synthetic/.codex/skills/review",
						status: "conflict"
					})
				]
			},
			workstation: { localSkills: [local("workstation-review", "review")] }
		},
		skills: [shared("review", "review")]
	});
	const router = renderLibrary();
	const review = await row("review");
	expect(await within(review).findByText("Needs attention")).toBeInTheDocument();
	expect(rowNames()).toEqual(["review"]);
	expect(where(review)).toHaveTextContent("Laptop");
	expect(within(review).getByRole("link", { name: "review" })).toHaveAttribute("href", "/skills/review");
	expect(within(review).queryByRole("button", { name: /^Share/ })).not.toBeInTheDocument();
	expect(await copyLinks(review)).toEqual([
		["Shared skill", "/skills/review"],
		["Laptop /home/synthetic/.claude/skills/review", "/devices/laptop/local/claude-review"],
		["Laptop /home/synthetic/.codex/skills/review", "/devices/laptop/local/codex-review"],
		["Workstation", "/devices/workstation/local/workstation-review"]
	]);

	// Workstation never received the shared skill, so its filtered row opens its own copy.
	await router.navigate("/?device=workstation");
	await waitFor(() =>
		expect(screen.getByRole("link", { name: "review" })).toHaveAttribute(
			"href",
			"/devices/workstation/local/workstation-review"
		)
	);
	await router.navigate("/?device=laptop");
	await waitFor(() => expect(screen.getByRole("link", { name: "review" })).toHaveAttribute("href", "/skills/review"));
});

it("describes unshared skills from their devices", async () => {
	stubServer({
		inventories: {
			laptop: {
				localSkills: [
					// An older device sends no description.
					local("lint", "lint-rules"),
					local("review-laptop", "review", { description: null }),
					local("sql-laptop", "sql", { description: "Laptop words" }),
					local("helper", "helper", { kind: "system", targetIds: ["codex"] })
				]
			},
			workstation: {
				localSkills: [
					local("review-workstation", "review", { description: "Workstation words" }),
					local("sql-workstation", "sql", { description: "Other words" })
				]
			}
		},
		skills: []
	});
	const router = renderLibrary("/?builtins=1");
	const primary = async (name: string) => (await row(name)).querySelector('[data-cell="primary"]')!.textContent;
	await waitFor(async () => expect(await primary("review")).toBe("reviewWorkstation words"));
	expect(await primary("sql")).toBe("sqlLaptop words");
	expect(await primary("lint-rules")).toBe("lint-rules");
	expect(await primary("helper")).toBe("helperBuilt-in · Codex");

	// A device filter opens that device's copy, so the description comes from it too.
	await router.navigate("/?device=workstation");
	await waitFor(async () => expect(await primary("sql")).toBe("sqlOther words"));
});

it("shows a shared copy that has not reached its device yet as waiting", async () => {
	stubServer({
		devices: [laptop],
		inventories: { laptop: { observed: [delivered("fresh", "pending", { appliedRevisionId: null })] } },
		skills: [shared("fresh", "fresh-skill")]
	});
	renderLibrary();
	const fresh = await row("fresh-skill");
	expect(where(fresh)).toHaveTextContent("Laptop");
	expect(within(fresh).getByText("Waiting for Laptop")).toBeInTheDocument();
});

it("clears Library filters and returns focus to search while preserving the create draft", async () => {
	stubServer({ devices: [], inventories: {}, skills: [] });
	const router = renderLibrary(
		"/?q=helper&group=computer&device=laptop&builtins=1&show=deleted&filter=shared&source=shortcut"
	);
	const user = userEvent.setup();
	await user.click(screen.getByRole("button", { name: "New skill" }));
	await user.type(screen.getByLabelText("Name"), "draft-skill");
	await user.click(screen.getByRole("button", { name: "Close" }));
	const search = screen.getByRole("searchbox");
	expect(search).toHaveValue("helper");
	await user.click(screen.getByRole("button", { name: "Clear filters" }));
	expect(router.state.location.search).toBe("?source=shortcut");
	expect(search).toHaveValue("");
	expect(search).toHaveFocus();
	expect(screen.queryByRole("button", { name: /Remove filter/ })).not.toBeInTheDocument();
	expect(screen.queryByRole("button", { name: "Clear filters" })).not.toBeInTheDocument();
	await user.click(screen.getByRole("button", { name: /New skill|Create skill or import ZIP/ }));
	expect(screen.getByLabelText("Name")).toHaveValue("draft-skill");
	expect(screen.getByLabelText("Name")).toHaveFocus();
});

it("imports a ZIP by name, locks the form while saving, and retries with the same operation", async () => {
	const posts: { url: string; body: Record<string, unknown> }[] = [];
	stubServer({
		devices: [],
		inventories: {},
		skills: [shared("review", "code-review")],
		onPost: (url, body) => {
			posts.push({ url, body: body as Record<string, unknown> });
			if (posts.length === 1) throw new TypeError("Synthetic disconnected transport");
			return { outcome: "conflict", skillId: "imported", operationId: "operation" };
		}
	});
	renderLibrary();
	const user = userEvent.setup();
	await user.click(await screen.findByRole("button", { name: "New skill" }));
	await user.click(screen.getByRole("button", { name: "Import a ZIP" }));
	const archive = new File(["zip"], "skill.zip", { type: "application/zip" });
	// jsdom does not implement File.arrayBuffer.
	archive.arrayBuffer = async () => new TextEncoder().encode("zip").buffer;
	await user.upload(screen.getByLabelText("ZIP file"), archive);
	await user.type(screen.getByLabelText("Name"), "imported");
	// jsdom does not see an uploaded file as filling a required input, so submit past its validation.
	const form = screen.getByRole("button", { name: "Import ZIP" }).closest("form")!;
	fireEvent.submit(form);
	// Edits made during the request would be lost when it succeeds.
	expect(screen.getByLabelText("Name")).toHaveAttribute("readonly");
	expect(screen.getByRole("button", { name: "From scratch" })).toBeDisabled();
	expect(await screen.findByText(/Submit again to check its result/)).toBeInTheDocument();
	fireEvent.submit(form);
	expect(await screen.findByText(/This change created a conflict/)).toBeInTheDocument();
	expect(posts).toHaveLength(2);
	expect(posts[0]).toEqual({
		url: "/api/library/imports/archive",
		body: { operationId: expect.any(String), name: "imported", archiveBase64: btoa("zip") }
	});
	expect(posts[1]).toEqual(posts[0]);
});
