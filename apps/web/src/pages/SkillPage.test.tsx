import "fake-indexeddb/auto";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { act, cleanup, render, screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { MemoryRouter, Route, Routes } from "react-router-dom";
import { afterEach, beforeEach, expect, it, vi } from "vitest";
import { SkillPage } from "./SkillPage";
import { textFile, writeDraft, readDraft } from "../editor/files";
import * as draftStorage from "../editor/files";
import type { SkillFilesEditorProps } from "../components/SkillFilesEditor";

vi.mock("../components/SkillFilesEditor", () => ({
	SkillFilesEditor: ({ files, onChange, readOnly }: SkillFilesEditorProps) => (
		<textarea
			aria-label="Draft file"
			readOnly={readOnly}
			value={atob(files[0]?.contentBase64 ?? "")}
			onChange={event =>
				onChange(
					files.map((file, index) => (index === 0 ? { ...file, contentBase64: btoa(event.target.value) } : file))
				)
			}
		/>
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
					description: "fixture",
					validationStatus: "valid"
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
	expect(screen.getByRole("region", { name: "Computer delivery for original-name" })).toBeInTheDocument();
	expect(screen.getByText(/The shared skill was deleted/)).toBeInTheDocument();
	const editor = screen.getByRole("textbox", { name: "Draft file" });
	expect(editor).not.toHaveAttribute("readonly");
	expect(editor).toHaveValue("draft body\n");
	// The browser textarea displays CRLF as LF, while untouched submitted bytes remain original.
	expect(screen.getByRole("button", { name: "Save" })).toBeEnabled();
	await user.click(screen.getByRole("button", { name: "Save" }));
	await screen.findByText(/Your version was preserved as a conflict/);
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

function mountEditor(sharingStopped = false) {
	vi.stubGlobal(
		"fetch",
		vi.fn(async (input: string, init?: RequestInit) => {
			const payload =
				init?.method === "POST"
					? { outcome: "published", revisionId: "new", operationId: "save", skillId: "skill-one" }
					: input.includes("/snapshot")
						? {
								skillId: "skill-one",
								revisionId: input.includes("new") ? "new" : "base",
								name: "server",
								isTombstone: false,
								files: [textFile("SKILL.md", "server bytes")]
							}
						: input.endsWith("/history")
							? { revisions: [] }
							: {
									skill: {
										skillId: "skill-one",
										revisionId: "base",
										name: "server",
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
			<MemoryRouter initialEntries={["/skills/skill-one"]}>
				<Routes>
					<Route path="/skills/:skillId" element={<SkillPage csrfToken="fixture" />} />
				</Routes>
			</MemoryRouter>
		</QueryClientProvider>
	);
}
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
	await userEvent.setup().click(screen.getByRole("button", { name: "Discard changes" }));
	await waitFor(async () => expect(await readDraft("skill-one")).toBeNull());
	await userEvent.setup().type(editor, " saved");
	await userEvent.setup().click(screen.getByRole("button", { name: "Save" }));
	await screen.findByText(/Changes will sync to your computers/);
	expect(await readDraft("skill-one")).toBeNull();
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
	await user.type(editor, " changed");
	vi.spyOn(window, "confirm").mockReturnValue(true);
	await user.click(screen.getByRole("button", { name: "Discard changes" }));
	await act(async () => finish(saved));
	expect(editor).toHaveValue("server bytes");
	expect(screen.queryByText("Unsaved draft")).toBeNull();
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
	await userEvent.setup().click(screen.getByRole("button", { name: "Discard changes" }));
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
	expect(screen.getByRole("region", { name: "Computer delivery for server" })).toBeInTheDocument();
	expect(await screen.findByRole("textbox", { name: "Draft file" })).toHaveAttribute("readonly");
	expect(screen.getByRole("button", { name: "Save" })).toBeDisabled();
});
