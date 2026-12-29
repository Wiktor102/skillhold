import { act, cleanup, render, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { Link, MemoryRouter, Route, Routes } from "react-router-dom";
import { afterEach, expect, it, vi } from "vitest";
import type { SkillFilesEditorProps } from "../components/SkillFilesEditor";
import { LocalSkillPage } from "./LocalSkillPage";
vi.mock("../components/SkillFilesEditor", () => ({
	SkillFilesEditor: ({ files, onChange, readOnly, actions }: SkillFilesEditorProps) => (
		<section aria-label="Skill files">
			Local editor
			{actions}
			<textarea
				aria-label="Draft file"
				readOnly={readOnly}
				value={atob(files[0]?.contentBase64 ?? "")}
				onChange={event => onChange([{ ...files[0], contentBase64: btoa(event.target.value) }])}
			/>
		</section>
	)
}));
afterEach(() => {
	cleanup();
	vi.unstubAllGlobals();
});
const owner = {
	deviceId: "device",
	name: "Personal laptop",
	state: "online",
	revokedAt: null,
	platform: "Linux",
	agentVersion: "1",
	negotiatedProtocol: 1,
	capabilities: [],
	createdAt: new Date().toISOString(),
	lastSeenAt: new Date().toISOString()
};
it("automatically reads on opening and retries failed relay outcomes with the same operation", async () => {
	const commands: unknown[] = [];
	vi.stubGlobal(
		"fetch",
		vi.fn(async (url: string, init?: RequestInit) => {
			if (url === "/api/devices") return new Response(JSON.stringify({ devices: [owner], pairings: [] }));
			if (init?.method === "POST") {
				commands.push(JSON.parse(String(init.body)));
				return Response.json(
					commands.length === 1 ? { status: "failed", errorCode: "local_command_failed" } : readResult()
				);
			}
			return new Response(
				JSON.stringify({
					targets: [],
					desired: [],
					observed: [],
					localSkills: [
						{
							skillId: "skill",
							name: "Local notes",
							revisionId: "local-revision",
							kind: "personal",
							status: "available"
						}
					],
					lastReportedAt: new Date().toISOString()
				})
			);
		})
	);
	render(
		<QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
			<MemoryRouter initialEntries={["/devices/device/local/skill"]}>
				<Routes>
					<Route path="/devices/:deviceId/local/:skillId" element={<LocalSkillPage csrfToken="csrf" />} />
				</Routes>
			</MemoryRouter>
		</QueryClientProvider>
	);
	await screen.findByRole("heading");
	expect(await screen.findByText(/Only on Personal laptop/)).toBeInTheDocument();

	expect(await screen.findByRole("alert")).toHaveTextContent("local_command_failed");
	expect(screen.queryByText("Local editor")).not.toBeInTheDocument();
	expect(screen.queryByText("Saved", { exact: true })).not.toBeInTheDocument();
	await userEvent.click(screen.getByRole("button", { name: "Retry same action" }));
	await waitFor(() => expect(commands).toHaveLength(2));
	expect(commands[1]).toEqual(commands[0]);
	expect(await screen.findByRole("textbox", { name: "Draft file" })).toHaveValue("Local notes bytes");
	expect(commands[0]).toMatchObject({
		action: "read",
		skillId: "skill",
		expectedRevisionId: "local-revision"
	});
});

it("explains that a skill is too large without offering a retry", async () => {
	vi.stubGlobal(
		"fetch",
		vi.fn(async (url: string, init?: RequestInit) => {
			if (url === "/api/devices") return Response.json({ devices: [owner], pairings: [] });
			if (init?.method === "POST") return Response.json({ status: "failed", errorCode: "local_skill_too_large" });
			return Response.json({
				targets: [],
				desired: [],
				observed: [],
				lastReportedAt: new Date().toISOString(),
				localSkills: [{ skillId: "skill", name: "huge", revisionId: null, kind: "personal", status: "invalid" }]
			});
		})
	);
	render(
		<QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
			<MemoryRouter initialEntries={["/devices/device/local/skill"]}>
				<Routes>
					<Route path="/devices/:deviceId/local/:skillId" element={<LocalSkillPage csrfToken="csrf" />} />
				</Routes>
			</MemoryRouter>
		</QueryClientProvider>
	);
	expect(await screen.findByRole("alert")).toHaveTextContent("up to 2,000 files and 64 MB");
	expect(screen.queryByRole("button", { name: "Retry same action" })).not.toBeInTheDocument();
});

it("keeps the draft editable when the server refuses a save as too large", async () => {
	vi.stubGlobal(
		"fetch",
		vi.fn(async (url: string, init?: RequestInit) => {
			if (url === "/api/devices") return Response.json({ devices: [owner], pairings: [] });
			if (init?.method === "POST") {
				const request = JSON.parse(String(init.body)) as { action: string };
				return request.action === "read" ? Response.json(readResult()) : new Response(null, { status: 413 });
			}
			return Response.json(localInventory());
		})
	);
	render(
		<QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
			<MemoryRouter initialEntries={["/devices/device/local/skill"]}>
				<Routes>
					<Route path="/devices/:deviceId/local/:skillId" element={<LocalSkillPage csrfToken="csrf" />} />
				</Routes>
			</MemoryRouter>
		</QueryClientProvider>
	);
	await userEvent.type(await screen.findByRole("textbox", { name: "Draft file" }), " edited");
	await userEvent.click(screen.getByRole("button", { name: "Save" }));

	expect(await screen.findByRole("alert")).toHaveTextContent("too large to open or save in the dashboard");
	expect(screen.queryByRole("button", { name: "Retry same action" })).not.toBeInTheDocument();
	expect(screen.getByRole("textbox", { name: "Draft file" })).toHaveValue("Local notes bytes edited");
	expect(screen.getByRole("textbox", { name: "Draft file" })).not.toHaveAttribute("readonly");
	expect(screen.getByRole("button", { name: "Save" })).toBeEnabled();
});

it("blocks local actions on a revoked owning device even with recent inventory", async () => {
	vi.stubGlobal(
		"fetch",
		vi.fn(
			async (url: string) =>
				new Response(
					JSON.stringify(
						url === "/api/devices"
							? {
									devices: [{ ...owner, revokedAt: new Date().toISOString(), state: "revoked" }],
									pairings: []
								}
							: {
									targets: [],
									desired: [],
									observed: [],
									localSkills: [
										{
											skillId: "skill",
											name: "Local notes",
											revisionId: "revision",
											kind: "personal",
											status: "available"
										}
									],
									lastReportedAt: new Date().toISOString()
								}
					)
				)
		)
	);
	render(
		<QueryClientProvider client={new QueryClient()}>
			<MemoryRouter initialEntries={["/devices/device/local/skill"]}>
				<Routes>
					<Route path="/devices/:deviceId/local/:skillId" element={<LocalSkillPage csrfToken="csrf" />} />
				</Routes>
			</MemoryRouter>
		</QueryClientProvider>
	);
	expect(await screen.findByRole("button", { name: "Share" })).toBeDisabled();
	await userEvent.click(screen.getByRole("button", { name: "Skill actions" }));
	expect(screen.getByRole("button", { name: "Read from Personal laptop" })).toBeDisabled();
	expect(
		await screen.findByText("Personal laptop was removed from Skillhold, so this skill can't be read or changed.")
	).toBeInTheDocument();
	expect(screen.getByText("Device removed")).toBeInTheDocument();
});

it("automatically reads built-ins and keeps their name and files read-only", async () => {
	const commands: Record<string, unknown>[] = [];
	vi.stubGlobal(
		"fetch",
		vi.fn(async (url: string, init?: RequestInit) => {
			if (url === "/api/devices") return Response.json({ devices: [owner], pairings: [] });
			if (init?.method === "POST") {
				commands.push(JSON.parse(String(init.body)));
				return Response.json({
					status: "ok",
					name: "builtin",
					revisionId: "revision",
					files: [{ relativePath: "SKILL.md", contentBase64: btoa("Built-in bytes"), isExecutable: false }]
				});
			}
			return Response.json({
				targets: [],
				desired: [],
				observed: [],
				lastReportedAt: new Date().toISOString(),
				localSkills: [
					{
						skillId: "skill",
						name: "builtin",
						revisionId: "revision",
						kind: "system",
						status: "available",
						targetIds: ["codex"],
						location: "/fixture/codex/system/builtin"
					}
				]
			});
		})
	);
	render(
		<QueryClientProvider client={new QueryClient()}>
			<MemoryRouter initialEntries={["/devices/device/local/skill"]}>
				<Routes>
					<Route path="/devices/:deviceId/local/:skillId" element={<LocalSkillPage csrfToken="csrf" />} />
				</Routes>
			</MemoryRouter>
		</QueryClientProvider>
	);
	expect(await screen.findByText("Built-in · Codex on Personal laptop")).toBeInTheDocument();
	await userEvent.click(screen.getByRole("button", { name: "Skill folder on Personal laptop" }));
	expect(screen.getByText("/fixture/codex/system/builtin")).toBeInTheDocument();

	expect(await screen.findByRole("textbox", { name: "Draft file" })).toHaveAttribute("readonly");
	await waitFor(() => expect(screen.queryByRole("button", { name: "Save" })).not.toBeInTheDocument());
	expect(screen.queryByText("•••")).not.toBeInTheDocument();
	expect(commands[0]).toMatchObject({ action: "read", expectedRevisionId: "revision" });
});

it("links an associated local version to sharing without offering duplicate promotion", async () => {
	vi.stubGlobal(
		"fetch",
		vi.fn(async (url: string, init?: RequestInit) => {
			if (init?.method === "POST") return Response.json(readResult("local-name"));
			return Response.json(
				url === "/api/devices"
					? { devices: [owner], pairings: [] }
					: url.includes("/api/library")
						? { skills: [{ skillId: "shared", name: "shared-name" }] }
						: {
								targets: [],
								desired: [],
								observed: [],
								lastReportedAt: new Date().toISOString(),
								localSkills: [
									{
										skillId: "skill",
										name: "local-name",
										revisionId: "revision",
										kind: "personal",
										status: "available",
										sharedSkillId: "shared",
										relationship: "exception"
									}
								]
							}
			);
		})
	);
	render(
		<QueryClientProvider client={new QueryClient()}>
			<MemoryRouter initialEntries={["/devices/device/local/skill"]}>
				<Routes>
					<Route path="/devices/:deviceId/local/:skillId" element={<LocalSkillPage csrfToken="csrf" />} />
				</Routes>
			</MemoryRouter>
		</QueryClientProvider>
	);
	await screen.findByRole("link", { name: "shared-name" });
	await screen.findByRole("textbox", { name: "Draft file" });
	await userEvent.click(screen.getByLabelText("Skill actions"));
	expect(screen.getByRole("link", { name: "Open the shared skill" })).toHaveAttribute("href", "/skills/shared");
	expect(screen.queryByRole("button", { name: "Share" })).not.toBeInTheDocument();
	expect(screen.getByRole("button", { name: "Delete from Personal laptop" })).toBeEnabled();
	const user = userEvent.setup();
	const trigger = screen.getByRole("button", { name: "Skill actions" });
	expect(trigger).toHaveAttribute("aria-expanded", "true");
	trigger.focus();
	await user.tab();
	expect(screen.getByRole("button", { name: "Rename" })).toHaveFocus();
	await user.tab();
	expect(screen.getByRole("button", { name: "Reload from Personal laptop" })).toHaveFocus();
	await user.tab();
	expect(screen.getByRole("link", { name: "Open the shared skill" })).toHaveFocus();
	await user.tab();
	expect(screen.getByRole("button", { name: "Delete from Personal laptop" })).toHaveFocus();
	await user.keyboard("{Escape}");
	expect(trigger).toHaveFocus();
	expect(trigger).toHaveAttribute("aria-expanded", "false");
	expect(screen.queryByRole("link", { name: "Open the shared skill" })).not.toBeInTheDocument();
	await user.keyboard("{Enter}");
	expect(trigger).toHaveAttribute("aria-expanded", "true");
	await user.click(screen.getByRole("heading", { name: "local-name" }));
	expect(trigger).toHaveAttribute("aria-expanded", "false");
	await user.click(trigger);
	for (let step = 0; step < 5; step++) await user.tab();
	expect(trigger).toHaveAttribute("aria-expanded", "false");
});

it("waits for publication before opening the shared identity returned by sharing", async () => {
	let published = false;
	const commands: Record<string, unknown>[] = [];
	vi.stubGlobal(
		"fetch",
		vi.fn(async (url: string, init?: RequestInit) => {
			if (url === "/api/devices") return Response.json({ devices: [owner], pairings: [] });
			if (url.includes("/api/library"))
				return Response.json({ skills: published ? [{ skillId: "shared-identity", isShared: true }] : [] });
			if (init?.method === "POST") {
				const request = JSON.parse(String(init.body)) as Record<string, unknown>;
				commands.push(request);
				return Response.json(
					request.action === "read" ? readResult("notes") : { status: "ok", skillId: "shared-identity" }
				);
			}
			return Response.json({
				targets: [],
				desired: [],
				observed: [],
				lastReportedAt: new Date().toISOString(),
				localSkills: [
					{ skillId: "skill", name: "notes", revisionId: "local-revision", kind: "personal", status: "available" }
				]
			});
		})
	);
	const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
	render(
		<QueryClientProvider client={client}>
			<MemoryRouter initialEntries={["/devices/device/local/skill"]}>
				<Routes>
					<Route path="/devices/:deviceId/local/:skillId" element={<LocalSkillPage csrfToken="csrf" />} />
					<Route path="/skills/shared-identity" element={<h1>Shared notes</h1>} />
				</Routes>
			</MemoryRouter>
		</QueryClientProvider>
	);
	await screen.findByRole("textbox", { name: "Draft file" });
	await userEvent.click(screen.getByRole("button", { name: "Share" }));
	await screen.findByText(/Sharing queued/);
	expect(screen.queryByRole("heading", { name: "Shared notes" })).not.toBeInTheDocument();
	expect(commands.map(command => command.action)).toEqual(["read", "promote"]);
	expect(commands[1]).toMatchObject({ action: "promote", skillId: "skill", expectedRevisionId: "loaded-revision" });
	published = true;
	await client.invalidateQueries({ queryKey: ["library"] });
	await screen.findByRole("heading", { name: "Shared notes" });
});

it("keeps failed sharing on the local route and retries the same operation", async () => {
	const commands: Record<string, unknown>[] = [];
	vi.stubGlobal(
		"fetch",
		vi.fn(async (url: string, init?: RequestInit) => {
			if (url === "/api/devices") return Response.json({ devices: [owner], pairings: [] });
			if (init?.method === "POST") {
				const request = JSON.parse(String(init.body)) as Record<string, unknown>;
				commands.push(request);
				return Response.json(
					request.action === "read" ? readResult("notes") : { status: "failed", errorCode: "local_command_failed" }
				);
			}
			return Response.json({
				targets: [],
				desired: [],
				observed: [],
				lastReportedAt: new Date().toISOString(),
				localSkills: [
					{ skillId: "skill", name: "notes", revisionId: "local-revision", kind: "personal", status: "available" }
				]
			});
		})
	);
	render(
		<QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
			<MemoryRouter initialEntries={["/devices/device/local/skill"]}>
				<Routes>
					<Route path="/devices/:deviceId/local/:skillId" element={<LocalSkillPage csrfToken="csrf" />} />
				</Routes>
			</MemoryRouter>
		</QueryClientProvider>
	);
	await screen.findByRole("textbox", { name: "Draft file" });
	await userEvent.click(screen.getByRole("button", { name: "Share" }));
	await screen.findByRole("alert");
	expect(screen.getByRole("heading", { name: "notes" })).toBeInTheDocument();
	await userEvent.click(screen.getByRole("button", { name: "Retry same action" }));
	await waitFor(() => expect(commands).toHaveLength(3));
	expect(commands[2]).toEqual(commands[1]);
});

it.each(["following", "source"])("explains a %s relationship and protects shared delivery bookmarks", async relationship => {
	vi.stubGlobal(
		"fetch",
		vi.fn(async (url: string, init?: RequestInit) => {
			if (url === "/api/devices") return Response.json({ devices: [owner], pairings: [] });
			if (url.includes("/api/library")) return Response.json({ skills: [{ skillId: "shared", name: "shared-name" }] });
			if (init?.method === "POST")
				return Response.json({
					status: "ok",
					skillId: "skill",
					name: "notes",
					revisionId: "base",
					files: [{ relativePath: "SKILL.md", contentBase64: btoa("bytes"), isExecutable: false }]
				});
			return Response.json({
				targets: [],
				desired: [],
				observed: [],
				lastReportedAt: new Date().toISOString(),
				localSkills: [
					{
						skillId: "skill",
						name: "notes",
						revisionId: "base",
						kind: "personal",
						status: "available",
						sharedSkillId: "shared",
						relationship
					}
				]
			});
		})
	);
	render(
		<QueryClientProvider client={new QueryClient()}>
			<MemoryRouter initialEntries={["/devices/device/local/skill"]}>
				<Routes>
					<Route path="/devices/:deviceId/local/:skillId" element={<LocalSkillPage csrfToken="csrf" />} />
				</Routes>
			</MemoryRouter>
		</QueryClientProvider>
	);
	const editor = await screen.findByRole("textbox", { name: "Draft file" });
	if (relationship === "following") {
		expect(screen.getByText("Shared copy on Personal laptop")).toBeInTheDocument();
		expect(screen.getByRole("link", { name: "Edit the shared skill" })).toHaveAttribute("href", "/skills/shared");
		await userEvent.click(screen.getByLabelText("Skill actions"));
		expect(screen.queryByRole("button", { name: "Rename" })).not.toBeInTheDocument();
		expect(screen.queryByRole("button", { name: "Delete from Personal laptop" })).not.toBeInTheDocument();
	} else {
		expect(screen.getByText(/Changes here do not synchronize/)).toBeInTheDocument();
	}

	if (relationship === "following") {
		expect(editor).toHaveAttribute("readonly");
		await waitFor(() => expect(screen.queryByRole("button", { name: "Save" })).not.toBeInTheDocument());
	} else {
		expect(editor).not.toHaveAttribute("readonly");
		expect(screen.getByRole("button", { name: "Save" })).toBeInTheDocument();
	}
});

it.each([
	["exception", false],
	["source", false],
	["source", true]
] as const)(
	"reads a retained %s after deletion %s and re-shares stopped versions with the current local revision",
	async (relationship, isDeleted) => {
		const commands: Record<string, unknown>[] = [];
		vi.stubGlobal(
			"fetch",
			vi.fn(async (url: string, init?: RequestInit) => {
				if (url === "/api/devices") return Response.json({ devices: [owner], pairings: [] });
				if (url.includes("/api/library"))
					return Response.json({
						skills: [{ skillId: "shared", name: "notes", isShared: false, isDeleted }]
					});
				if (init?.method === "POST") {
					const request = JSON.parse(String(init.body));
					commands.push(request);
					return Response.json({
						status: "ok",
						name: "notes",
						revisionId: "read-revision",
						skillId: request.action === "promote" ? "shared" : undefined,
						files: [{ relativePath: "SKILL.md", contentBase64: btoa("local bytes"), isExecutable: false }]
					});
				}
				return Response.json({
					targets: [],
					desired: [],
					observed: [],
					lastReportedAt: new Date().toISOString(),
					localSkills: [
						{
							skillId: "skill",
							name: "notes",
							revisionId: "inventory-revision",
							kind: "personal",
							status: "available",
							sharedSkillId: "shared",
							relationship
						}
					]
				});
			})
		);
		render(
			<QueryClientProvider client={new QueryClient()}>
				<MemoryRouter initialEntries={["/devices/device/local/skill"]}>
					<Routes>
						<Route path="/devices/:deviceId/local/:skillId" element={<LocalSkillPage csrfToken="csrf" />} />
					</Routes>
				</MemoryRouter>
			</QueryClientProvider>
		);

		await screen.findByText("Local editor");
		if (isDeleted) {
			await userEvent.click(screen.getByLabelText("Skill actions"));
			expect(screen.getByRole("link", { name: "Open the shared skill" })).toBeInTheDocument();
			expect(screen.queryByRole("button", { name: "Share" })).not.toBeInTheDocument();
			return;
		}
		await userEvent.click(await screen.findByRole("button", { name: "Share" }));
		await screen.findByText(/Sharing queued/);
		expect(commands[1]).toMatchObject({ action: "promote", skillId: "skill", expectedRevisionId: "read-revision" });
		expect(screen.queryByRole("link", { name: "Open the shared skill" })).not.toBeInTheDocument();
	}
);

function readResult(name = "Local notes") {
	return {
		status: "ok",
		name,
		revisionId: "loaded-revision",
		files: [{ relativePath: "SKILL.md", contentBase64: btoa(`${name} bytes`), isExecutable: false }]
	};
}
function localInventory(lastReportedAt = new Date().toISOString()) {
	return {
		targets: [],
		desired: [],
		observed: [],
		lastReportedAt,
		localSkills: ["skill", "second"].map(skillId => ({
			skillId,
			name: skillId,
			revisionId: "inventory-revision",
			kind: "personal",
			status: "available"
		}))
	};
}
function mountLocal(csrfToken: string | null = "csrf") {
	const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
	render(
		<QueryClientProvider client={client}>
			<MemoryRouter initialEntries={["/devices/device/local/skill"]}>
				<Link to="/devices/device/local/second">Open second</Link>
				<Link to="/devices/device/local/skill">Open first</Link>
				<Routes>
					<Route path="/devices/:deviceId/local/:skillId" element={<LocalSkillPage csrfToken={csrfToken} />} />
				</Routes>
			</MemoryRouter>
		</QueryClientProvider>
	);
	return client;
}

it.each(["offline", "revoked", "missing csrf"])("does not automatically read when %s", async gate => {
	const commands: unknown[] = [];
	vi.stubGlobal(
		"fetch",
		vi.fn(async (url: string, init?: RequestInit) => {
			if (init?.method === "POST") {
				commands.push(init.body);
				return Response.json(readResult());
			}
			if (url === "/api/devices")
				return Response.json({
					devices: [{ ...owner, ...(gate === "revoked" ? { state: "revoked" } : {}) }],
					pairings: []
				});
			return Response.json(localInventory(gate === "offline" ? "2000-01-01T00:00:00Z" : undefined));
		})
	);
	const client = mountLocal(gate === "missing csrf" ? null : "csrf");
	await userEvent.click(await screen.findByRole("button", { name: "Skill actions" }));
	expect(screen.getByRole("button", { name: "Read from Personal laptop" })).toBeDisabled();
	await act(async () => {
		await client.refetchQueries();
	});
	expect(commands).toHaveLength(0);
	if (gate === "missing csrf") expect(screen.getByRole("alert")).toHaveTextContent("Sign in again");
});

it("loads automatically once, preserves drafts across metadata refreshes, and allows deliberate reload", async () => {
	const commands: Record<string, unknown>[] = [];
	vi.stubGlobal(
		"fetch",
		vi.fn(async (url: string, init?: RequestInit) => {
			if (init?.method === "POST") {
				commands.push(JSON.parse(String(init.body)));
				return Response.json(readResult());
			}
			return Response.json(url === "/api/devices" ? { devices: [owner], pairings: [] } : localInventory());
		})
	);
	const client = mountLocal();
	const editor = await screen.findByRole("textbox", { name: "Draft file" });
	expect(editor).toHaveValue("Local notes bytes");
	expect(screen.getByText("Unsaved draft")).toHaveAttribute("aria-hidden", "true");
	expect(screen.getByRole("button", { name: "Discard" })).toBeDisabled();
	await act(async () => {
		await client.refetchQueries();
	});
	expect(commands).toHaveLength(1);
	await userEvent.click(screen.getByRole("button", { name: "Skill actions" }));
	await userEvent.click(screen.getByRole("button", { name: "Reload from Personal laptop" }));
	await waitFor(() => expect(commands).toHaveLength(2));
	await waitFor(() => expect(editor).not.toHaveAttribute("readonly"));
	await userEvent.clear(editor);
	await userEvent.type(editor, "Unsaved edit");
	await act(async () => {
		await client.refetchQueries();
	});
	expect(editor).toHaveValue("Unsaved edit");
	expect(screen.getByText("Unsaved draft")).toHaveAttribute("aria-hidden", "false");
	expect(screen.getByRole("button", { name: "Discard" })).toBeEnabled();
	await userEvent.click(screen.getByRole("button", { name: "Skill actions" }));
	expect(screen.getByRole("button", { name: "Reload from Personal laptop" })).toBeDisabled();
	expect(commands).toHaveLength(2);
	expect(commands.every(command => command.action === "read")).toBe(true);
});

it("ignores a pending read from the previous skill route and clears drafts on route changes", async () => {
	let finishFirst!: (response: Response) => void;
	const commands: Record<string, unknown>[] = [];
	vi.stubGlobal(
		"fetch",
		vi.fn(async (url: string, init?: RequestInit) => {
			if (init?.method === "POST") {
				const command = JSON.parse(String(init.body));
				commands.push(command);
				if (commands.length === 1)
					return new Promise<Response>(resolve => {
						finishFirst = resolve;
					});
				return Response.json(readResult(command.skillId === "second" ? "Second content" : "First content"));
			}
			return Response.json(url === "/api/devices" ? { devices: [owner], pairings: [] } : localInventory());
		})
	);
	mountLocal();
	await screen.findByText("Loading from Personal laptop…");
	await userEvent.click(screen.getByRole("link", { name: "Open second" }));
	const editor = await screen.findByRole("textbox", { name: "Draft file" });
	expect(editor).toHaveValue("Second content bytes");
	await act(async () => {
		finishFirst(Response.json(readResult("Stale first content")));
	});
	expect(editor).toHaveValue("Second content bytes");
	await userEvent.clear(editor);
	await userEvent.type(editor, "Second draft");
	await userEvent.click(screen.getByRole("link", { name: "Open first" }));
	await waitFor(() => expect(screen.getByRole("textbox", { name: "Draft file" })).toHaveValue("First content bytes"));
	expect(commands.map(command => command.skillId)).toEqual(["skill", "second", "skill"]);
});

it("renames from the skill menu and saves the new name on the device", async () => {
	const commands: Record<string, unknown>[] = [];
	vi.stubGlobal(
		"fetch",
		vi.fn(async (url: string, init?: RequestInit) => {
			if (init?.method === "POST") {
				const command = JSON.parse(String(init.body));
				commands.push(command);
				return Response.json(
					command.action === "edit" ? { ...readResult(command.name), files: null } : readResult()
				);
			}
			return Response.json(url === "/api/devices" ? { devices: [owner], pairings: [] } : localInventory());
		})
	);
	Object.defineProperties(HTMLDialogElement.prototype, {
		showModal: {
			configurable: true,
			value(this: HTMLDialogElement) {
				this.setAttribute("open", "");
			}
		},
		close: {
			configurable: true,
			value(this: HTMLDialogElement) {
				this.removeAttribute("open");
			}
		}
	});
	mountLocal();
	await screen.findByRole("textbox", { name: "Draft file" });
	const user = userEvent.setup();
	await user.click(screen.getByRole("button", { name: "Skill actions" }));
	await user.click(screen.getByRole("button", { name: "Rename" }));
	const form = screen.getByRole("dialog", { name: "Rename skill" });
	const input = within(form).getByRole("textbox", { name: "Skill name" });
	expect(input).toHaveValue("Local notes");
	await user.clear(input);
	await user.type(input, "renamed-notes");
	await user.click(within(form).getByRole("button", { name: "Save name" }));
	await screen.findByText("Saved on this device.");
	expect(commands[1]).toMatchObject({ action: "edit", name: "renamed-notes", expectedRevisionId: "loaded-revision" });
});

it("keeps Discard for a draft once the skill stops being editable, and blocks renaming offline", async () => {
	let inventory = localInventory();
	vi.stubGlobal(
		"fetch",
		vi.fn(async (url: string, init?: RequestInit) => {
			if (init?.method === "POST") return Response.json(readResult());
			return Response.json(url === "/api/devices" ? { devices: [owner], pairings: [] } : inventory);
		})
	);
	vi.spyOn(window, "confirm").mockReturnValue(true);
	const client = mountLocal();
	const editor = await screen.findByRole("textbox", { name: "Draft file" });
	await waitFor(() => expect(editor).not.toHaveAttribute("readonly"));
	await userEvent.type(editor, " edited");
	inventory = localInventory("2000-01-01T00:00:00Z");
	await act(async () => {
		await client.refetchQueries();
	});
	await userEvent.click(screen.getByRole("button", { name: "Skill actions" }));
	expect(screen.getByRole("button", { name: "Rename" })).toBeDisabled();
	inventory = {
		...localInventory(),
		localSkills: localInventory().localSkills.map(item => ({ ...item, kind: "system" }))
	};
	await act(async () => {
		await client.refetchQueries();
	});
	await waitFor(() => expect(screen.queryByRole("button", { name: "Save" })).not.toBeInTheDocument());
	await userEvent.click(screen.getByRole("button", { name: "Discard" }));
	expect(screen.queryByText("Unsaved draft")).not.toBeInTheDocument();
});
