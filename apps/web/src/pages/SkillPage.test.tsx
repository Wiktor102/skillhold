import "fake-indexeddb/auto";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { act, cleanup, render, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { MemoryRouter, Route, Routes } from "react-router-dom";
import { afterEach, beforeEach, expect, it, vi } from "vitest";
import { SkillPage } from "./SkillPage";
import { textFile, writeDraft, readDraft } from "../editor/files";
import * as draftStorage from "../editor/files";
import type { SkillFilesEditorProps } from "../components/SkillFilesEditor";

vi.mock("../components/SkillFilesEditor", () => ({
	SkillFilesEditor: ({ files, onChange, readOnly, actions }: SkillFilesEditorProps) => (
		<section aria-label="Skill files">
			{actions}
			<textarea
				aria-label="Draft file"
				readOnly={readOnly}
				value={atob(files[0]?.contentBase64 ?? "")}
				onChange={event =>
					onChange(
						files.map((file, index) =>
							index === 0 ? { ...file, contentBase64: btoa(event.target.value) } : file
						)
					)
				}
			/>
		</section>
	)
}));

beforeEach(async () => {
	await writeDraft("skill-one", null);
});
afterEach(() => {
	cleanup();
	vi.restoreAllMocks();
	vi.unstubAllGlobals();
});

it("retains an editable draft when the server deletes the skill and submits its old base into conflict", async () => {
	const files = [
		textFile("SKILL.md", "draft body\r\n"),
		{ relativePath: "asset.bin", contentBase64: "/wAB", isExecutable: true }
	];
	await writeDraft("skill-one", {
		version: 1,
		baseRevisionId: "old-revision",
		name: "draft-name",
		files,
		operationId: "stable-retry"
	});
	let deleted = false;
	let submitted: Record<string, unknown> | null = null;
	const fetchMock = vi.fn(async (input: string, init?: RequestInit) => {
		let payload: unknown;
		if (init?.method === "POST") {
			submitted = JSON.parse(String(init.body)) as Record<string, unknown>;
			payload = {
				operationId: submitted.operationId,
				skillId: "skill-one",
				revisionId: null,
				outcome: "conflict",
				conflictId: "conflict-one"
			};
		} else if (String(input).includes("/snapshot")) {
			payload = {
				skillId: "skill-one",
				revisionId: deleted ? "tombstone" : "old-revision",
				name: "original-name",
				isTombstone: deleted,
				files: deleted ? [] : files
			};
		} else if (input === "/api/library/conflicts") {
			payload = { conflicts: [] };
		} else if (String(input).endsWith("/history")) {
			payload = { skillId: "skill-one", revisions: [] };
		} else {
			payload = {
				skill: {
					skillId: "skill-one",
					name: "original-name",
					revisionId: deleted ? "tombstone" : "old-revision",
					isDeleted: deleted,
					updatedAt: "2026-10-03T00:00:00Z",
					description: "fixture"
				},
				files: [],
				provenance: null
			};
		}
		return { ok: true, status: 200, json: async () => payload };
	});
	vi.stubGlobal("fetch", fetchMock);
	const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
	render(
		<QueryClientProvider client={client}>
			<MemoryRouter initialEntries={["/skills/skill-one"]}>
				<Routes>
					<Route path="/skills/:skillId" element={<SkillPage csrfToken="fixture-csrf" />} />
				</Routes>
			</MemoryRouter>
		</QueryClientProvider>
	);
	const user = userEvent.setup();
	await screen.findByRole("heading", { name: "original-name" });
	deleted = true;
	await client.invalidateQueries({ queryKey: ["library"] });
	await screen.findByText(/The server has a newer revision/);
	expect(screen.getByText("Deleted", { exact: true }).closest("header")).toBeInTheDocument();
	expect(screen.getByText(/The shared skill was deleted/)).toBeInTheDocument();
	const editor = screen.getByRole("textbox", { name: "Draft file" });
	expect(editor).not.toHaveAttribute("readonly");
	expect(editor).toHaveValue("draft body\n");
	// The browser textarea displays CRLF as LF, while untouched submitted bytes remain original.
	expect(screen.getByRole("button", { name: "Save" })).toBeEnabled();
	await user.click(screen.getByRole("button", { name: "Save" }));
	await screen.findByText(/your version was saved next to it/);
	expect(submitted).toMatchObject({
		expectedBaseRevisionId: "old-revision",
		name: "draft-name",
		operationId: "stable-retry",
		files
	});
	expect(editor).toHaveValue("draft body\n");
	await waitFor(async () => expect((await readDraft("skill-one"))?.files).toEqual(files));
	expect(screen.getByRole("button", { name: "Save" })).toBeEnabled();
});

function mountEditor(sharingStopped = false, hash = "") {
	let name = "server";
	let revisionId = "base";
	vi.stubGlobal(
		"fetch",
		vi.fn(async (input: string, init?: RequestInit) => {
			if (init?.method === "POST") {
				const request = JSON.parse(String(init.body));
				name = request.name;
				revisionId = "new";
				return Response.json({
					outcome: "published",
					revisionId,
					operationId: request.operationId,
					skillId: "skill-one"
				});
			}
			if (input === "/api/library/conflicts") return Response.json({ conflicts: [] });
			if (input === "/api/devices") {
				return Response.json({
					devices: sharingStopped
						? [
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
							]
						: [],
					pairings: []
				});
			}
			if (input === "/api/devices/laptop/deployment/") {
				return Response.json({
					targets: [],
					desired: [],
					observed: [],
					localSkills: [
						{
							skillId: "local-source",
							name: "server",
							revisionId: "local-base",
							kind: "personal",
							status: "available",
							sharedSkillId: "skill-one",
							relationship: "source"
						}
					]
				});
			}
			const payload = input.includes("/snapshot")
				? {
						skillId: "skill-one",
						revisionId: input.includes("new") ? "new" : "base",
						name,
						isTombstone: false,
						files: [textFile("SKILL.md", "server bytes")]
					}
				: input.endsWith("/history")
					? { revisions: [] }
					: {
							skill: {
								skillId: "skill-one",
								revisionId,
								name,
								description: "A fixture skill",
								isShared: !sharingStopped,
								isDeleted: false
							},
							files: [],
							provenance: null
						};
			return { ok: true, status: 200, json: async () => payload };
		})
	);
	const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
	return render(
		<QueryClientProvider client={client}>
			<MemoryRouter initialEntries={[`/skills/skill-one${hash}`]}>
				<Routes>
					<Route path="/skills/:skillId" element={<SkillPage csrfToken="fixture" />} />
				</Routes>
			</MemoryRouter>
		</QueryClientProvider>
	);
}

it("focuses the linked device when the skill and devices finish loading", async () => {
	mountEditor(true, "#computer-laptop");
	const row = (await screen.findByRole("button", { name: "Skill folders for Laptop" })).closest("li");
	expect(row).toHaveAttribute("id", "computer-laptop");
	await waitFor(() => expect(row).toHaveFocus());
});

it("waits for a delayed draft read before editing and never clears the stored draft during initialization", async () => {
	const saved = {
		version: 1 as const,
		baseRevisionId: "old",
		name: "retained",
		files: [textFile("SKILL.md", "retained bytes")],
		operationId: "retry"
	};
	let finish!: (draft: typeof saved) => void;
	vi.spyOn(draftStorage, "readDraft").mockImplementationOnce(
		() =>
			new Promise(resolve => {
				finish = resolve;
			})
	);
	const writes = vi.spyOn(draftStorage, "writeDraft");
	mountEditor();
	await screen.findByRole("heading", { name: "server" });
	expect(screen.queryByRole("textbox", { name: "Draft file" })).toBeNull();
	expect(writes).not.toHaveBeenCalled();
	await act(async () => finish(saved));
	expect(await screen.findByRole("textbox", { name: "Draft file" })).toHaveValue("retained bytes");
	expect(writes).not.toHaveBeenCalled();
});
it("shows failed writes while retaining editable bytes and can retry storage", async () => {
	mountEditor();
	const editor = await screen.findByRole("textbox", { name: "Draft file" });
	const write = vi.spyOn(draftStorage, "writeDraft").mockRejectedValue(new DOMException("full", "QuotaExceededError"));
	await userEvent.setup().type(editor, " changed");
	await screen.findByText(/Could not store your draft/);
	expect(editor).toHaveValue("server bytes changed");
	write.mockRestore();
	await userEvent.setup().click(screen.getByRole("button", { name: "Retry draft storage" }));
	await waitFor(() => expect(screen.queryByText(/Could not store your draft/)).toBeNull());

	expect((await readDraft("skill-one"))?.files).toEqual([textFile("SKILL.md", "server bytes changed")]);
});
it("removes persisted drafts on discard and save without a route revisit resurrecting them", async () => {
	const view = mountEditor();
	const editor = await screen.findByRole("textbox", { name: "Draft file" });
	await userEvent.setup().type(editor, " changed");
	vi.spyOn(window, "confirm").mockReturnValue(true);
	await userEvent.setup().click(screen.getByRole("button", { name: "Discard" }));
	await waitFor(async () => expect(await readDraft("skill-one")).toBeNull());
	await userEvent.setup().type(editor, " saved");
	await userEvent.setup().click(screen.getByRole("button", { name: "Save" }));
	await screen.findByText(/Changes will sync to your devices/);
	expect(await readDraft("skill-one")).toBeNull();
	// Discarding and saving refresh the skill, but load each version only once.
	const requested = vi.mocked(fetch).mock.calls.map(([url]) => String(url));
	expect(requested.filter(url => url.includes("/snapshot"))).toEqual([
		"/api/library/skills/skill-one/snapshot?revisionId=base",
		"/api/library/skills/skill-one/snapshot?revisionId=new"
	]);
	expect(requested.filter(url => url.endsWith("/history")).length).toBeGreaterThan(1);
	view.unmount();
	mountEditor();
	expect(await screen.findByRole("textbox", { name: "Draft file" })).toHaveValue("server bytes");
});

it("ignores a delayed recovery read after continuing, editing and discarding", async () => {
	const saved = {
		version: 1 as const,
		baseRevisionId: "old",
		name: "old draft",
		files: [textFile("SKILL.md", "old bytes")],
		operationId: "old retry"
	};
	let finish!: (draft: typeof saved) => void;
	vi.spyOn(draftStorage, "readDraft")
		.mockRejectedValueOnce(new Error("unavailable"))
		.mockImplementationOnce(
			() =>
				new Promise(resolve => {
					finish = resolve;
				})
		);
	mountEditor();
	await screen.findByText(/Could not load your browser draft/);
	const user = userEvent.setup();
	await user.click(screen.getByRole("button", { name: "Retry draft storage" }));
	await user.click(screen.getByRole("button", { name: "Continue without recovered draft" }));
	const editor = await screen.findByRole("textbox", { name: "Draft file" });
	const save = screen.getByRole("button", { name: "Save" });
	const discard = screen.getByRole("button", { name: "Discard" });
	await user.type(editor, " changed");
	expect(screen.getByRole("button", { name: "Save" })).toBe(save);
	expect(screen.getByRole("button", { name: "Discard" })).toBe(discard);
	expect(save).toBeEnabled();
	expect(discard).toBeEnabled();
	expect(screen.getByText("Unsaved draft")).toHaveAttribute("aria-hidden", "false");
	vi.spyOn(window, "confirm").mockReturnValue(true);
	await user.click(screen.getByRole("button", { name: "Discard" }));
	await act(async () => finish(saved));
	expect(editor).toHaveValue("server bytes");
	expect(screen.getByText("Unsaved draft")).toHaveAttribute("aria-hidden", "true");
	expect(screen.getByRole("button", { name: "Save" })).toBeDisabled();
	expect(await readDraft("skill-one")).toBeNull();
});

it("clears a load failure after recovery succeeds", async () => {
	vi.spyOn(draftStorage, "readDraft").mockRejectedValueOnce(new Error("unavailable"));
	mountEditor();
	await screen.findByText(/Could not load your browser draft/);
	await userEvent.setup().click(screen.getByRole("button", { name: "Retry draft storage" }));
	await screen.findByRole("textbox", { name: "Draft file" });
	expect(screen.queryByText(/Could not load your browser draft/)).toBeNull();
});
it("shows failed draft removal and retries without resurrecting discarded edits", async () => {
	mountEditor();
	const editor = await screen.findByRole("textbox", { name: "Draft file" });
	await userEvent.setup().type(editor, " retained");
	await waitFor(async () =>
		expect((await readDraft("skill-one"))?.files).toEqual([textFile("SKILL.md", "server bytes retained")])
	);
	const remove = vi.spyOn(IDBObjectStore.prototype, "delete").mockImplementation(() => {
		throw new Error("unavailable");
	});
	vi.spyOn(window, "confirm").mockReturnValue(true);
	await userEvent.setup().click(screen.getByRole("button", { name: "Discard" }));
	await screen.findByText(/Could not remove your browser draft/);
	expect(editor).toHaveValue("server bytes");
	remove.mockRestore();
	await userEvent.setup().click(screen.getByRole("button", { name: "Retry draft storage" }));
	await waitFor(() => expect(screen.queryByText(/Could not remove your browser draft/)).toBeNull());
	expect(await readDraft("skill-one")).toBeNull();
});
it("keeps editing in memory when the tiny tab identity cannot be read or written", async () => {
	vi.spyOn(Storage.prototype, "getItem").mockImplementation(() => {
		throw new Error("unavailable");
	});
	mountEditor();
	await screen.findByText(/Could not load your browser draft/);
	await userEvent.setup().click(screen.getByRole("button", { name: "Continue without recovered draft" }));
	const editor = await screen.findByRole("textbox", { name: "Draft file" });
	await userEvent.setup().type(editor, " memory");
	await screen.findByText(/Could not store your draft/);
	expect(editor).toHaveValue("server bytes memory");
	expect(editor).not.toHaveAttribute("readonly");
});

it("keeps stopped skill delivery available while its canonical editor remains read-only", async () => {
	mountEditor(true);
	expect(await screen.findByText(/Resolve any copies that still need attention/)).toBeInTheDocument();
	expect(await screen.findByRole("button", { name: /Manage devices/ })).toBeInTheDocument();
	expect(await screen.findByRole("textbox", { name: "Draft file" })).toHaveAttribute("readonly");
	expect(screen.queryByRole("button", { name: "Save" })).not.toBeInTheDocument();
	expect(screen.getByText("Not shared", { exact: true })).toBeInTheDocument();
	const header = screen.getByRole("heading", { name: "server" }).closest("header")!;
	expect(within(header).getByRole("button", { name: "Start sharing" })).toBeVisible();
	expect(within(header).queryByRole("button", { name: "Stop sharing…" })).not.toBeInTheDocument();
	const user = userEvent.setup();
	await user.click(screen.getByRole("button", { name: "Start sharing" }));
	expect(await screen.findByRole("link", { name: "server on Laptop" })).toHaveAttribute(
		"href",
		"/devices/laptop/local/local-source"
	);
	await user.click(screen.getByRole("button", { name: "Skill actions" }));
	expect(screen.getByRole("button", { name: "Rename" })).toBeDisabled();
	expect(screen.queryByRole("button", { name: "Delete shared skill…" })).not.toBeInTheDocument();
});

it("orders the shared detail, preserves keyboard access and renames through the revision save", async () => {
	const dialog = HTMLDialogElement.prototype;
	let returnFocus: HTMLElement | null = null;
	Object.defineProperties(dialog, {
		showModal: {
			configurable: true,
			value(this: HTMLDialogElement) {
				returnFocus = document.activeElement as HTMLElement;
				this.setAttribute("open", "");
				this.querySelector<HTMLElement>("select, button")?.focus();
			}
		},
		close: {
			configurable: true,
			value(this: HTMLDialogElement) {
				this.removeAttribute("open");
				returnFocus?.focus();
				returnFocus = null;
			}
		}
	});
	mountEditor();
	const editor = await screen.findByRole("textbox", { name: "Draft file" });
	const header = screen.getByRole("heading", { name: "server" }).closest("header")!;
	const files = screen.getByRole("region", { name: "Skill files" });
	// The editor follows the header directly, and its toolbar holds Discard and Save.
	expect(header.nextElementSibling).toBe(files);
	expect(within(files).getByRole("button", { name: "Save" })).toBeInTheDocument();
	expect(within(header).getByText("Shared", { exact: true })).toBeInTheDocument();
	expect(within(header).getByText("A fixture skill")).toBeInTheDocument();
	expect(await within(header).findByText("No paired devices")).toBeInTheDocument();
	expect(screen.queryByRole("textbox", { name: "Skill name" })).not.toBeInTheDocument();
	expect(screen.getByRole("button", { name: "Save" })).toBeDisabled();
	expect(screen.getByRole("button", { name: "Discard" })).toBeDisabled();

	const user = userEvent.setup();
	const actions = within(header).getByRole("button", { name: "Skill actions" });
	actions.focus();
	await user.keyboard("{Enter}");
	await user.tab();
	expect(screen.getByRole("button", { name: "Rename" })).toHaveFocus();
	expect(screen.getByRole("link", { name: "Export ZIP" })).toHaveAttribute("href", "/api/library/skills/skill-one/export");
	expect(screen.getByRole("button", { name: "Delete shared skill…" })).toBeEnabled();
	await user.keyboard("{Escape}");
	expect(actions).toHaveFocus();
	expect(screen.queryByRole("button", { name: "Rename" })).not.toBeInTheDocument();

	await user.click(actions);
	const menu = document.getElementById(actions.getAttribute("aria-controls")!)!;
	expect(
		Array.from(menu.children)
			.slice(-2)
			.map(item => item.textContent?.trim())
	).toEqual(["Stop sharing…", "Delete shared skill…"]);
	const stop = within(menu).getByRole("button", { name: "Stop sharing…" });
	expect(stop).toHaveAttribute("data-danger");
	expect(stop).toBeEnabled();
	await user.click(stop);
	const stopDialog = await screen.findByRole("dialog", { name: "Stop sharing this skill?" });
	expect(stopDialog).toBeVisible();
	await user.click(within(stopDialog).getByRole("button", { name: "Cancel" }));
	expect(actions).toHaveFocus();

	const confirm = vi.spyOn(window, "confirm").mockReturnValue(false);
	await user.click(actions);
	await user.click(screen.getByRole("button", { name: "Delete shared skill…" }));
	expect(confirm).toHaveBeenCalledWith(expect.stringContaining("Delete this shared skill"));
	expect(vi.mocked(fetch).mock.calls.some(([, init]) => init?.method === "POST")).toBe(false);

	await user.type(editor, " with edits");
	expect(screen.getByRole("button", { name: "Save" })).toBeEnabled();
	await user.click(actions);
	expect(screen.getByRole("button", { name: "Stop sharing…" })).toBeDisabled();
	expect(screen.getByRole("button", { name: "Delete shared skill…" })).toBeDisabled();
	await user.click(screen.getByRole("button", { name: "Rename" }));
	const form = screen.getByRole("dialog", { name: "Rename skill" });
	const input = within(form).getByRole("textbox", { name: "Skill name" });
	await user.clear(input);
	expect(within(form).getByRole("button", { name: "Save name and draft" })).toBeDisabled();
	await user.type(input, "renamed");
	await user.click(within(form).getByRole("button", { name: "Save name and draft" }));
	await screen.findByRole("heading", { name: "renamed" });
	const save = vi.mocked(fetch).mock.calls.find(([, init]) => init?.method === "POST");
	expect(save?.[0]).toBe("/api/library/skills/skill-one/revisions");
	expect(JSON.parse(String(save?.[1]?.body))).toMatchObject({
		name: "renamed",
		expectedBaseRevisionId: "base",
		files: [textFile("SKILL.md", "server bytes with edits")]
	});
});
