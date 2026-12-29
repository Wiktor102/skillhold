import "fake-indexeddb/auto";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { act, cleanup, render, screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { MemoryRouter } from "react-router-dom";
import { afterEach, beforeEach, expect, it, vi } from "vitest";
import { AppRoutes } from "./App";
import type { SkillFilesEditorProps } from "./components/SkillFilesEditor";
import { textFile, writeDraft } from "./editor/files";
// The app loads these pages on demand. Load them here, so no test spends its time limit on imports.
import "./pages/LocalSkillPage";
import "./pages/SkillPage";

const transport = vi.hoisted(() => ({
	reconnecting: undefined as (() => void) | undefined,
	reconnected: undefined as (() => void) | undefined,
	start: vi.fn(async () => {})
}));
vi.mock("@microsoft/signalr", () => ({
	LogLevel: { None: 0 },
	HubConnectionBuilder: class {
		withUrl() {
			return this;
		}
		withAutomaticReconnect() {
			return this;
		}
		configureLogging() {
			return this;
		}
		build() {
			return {
				start: transport.start,
				stop: async () => {},
				on() {},
				onreconnecting(callback: () => void) {
					transport.reconnecting = callback;
				},
				onreconnected(callback: () => void) {
					transport.reconnected = callback;
				}
			};
		}
	}
}));
// Exercise AppRoutes, the real dashboard hook and SkillPage. Only replace the
// transport and CodeMirror so the test can edit a draft without browser layout.
vi.mock("./components/SkillFilesEditor", () => ({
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

type SessionState = "authenticated" | "unavailable" | "offline" | "expired" | "unauthorized";
const skillId = "synthetic-reconnect-skill";

beforeEach(async () => {
	transport.reconnecting = undefined;
	transport.reconnected = undefined;
	transport.start.mockClear();
	await writeDraft(skillId, null);
});
afterEach(() => {
	cleanup();
	vi.unstubAllGlobals();
});

type User = ReturnType<typeof userEvent.setup>;
const sessionExpiredScreen = () => screen.queryByRole("dialog", { name: "Session expired" });

async function endSession() {
	await act(async () => transport.reconnecting?.());
	await screen.findByRole("dialog", { name: "Session expired" });
}

/** Signs in through the password form on the session-expired screen. */
async function signBackIn(user: User) {
	await user.type(screen.getByLabelText("Owner password"), "synthetic password");
	await user.click(screen.getByRole("button", { name: "Sign in" }));
	await waitFor(() => expect(sessionExpiredScreen()).not.toBeInTheDocument());
}

async function openDirtyEditor() {
	let state: SessionState = "authenticated";
	const fetchMock = vi.fn(async (input: string) => {
		if (state === "offline") throw new TypeError("Synthetic disconnected transport");
		let payload: unknown;
		let status = 200;
		if (input === "/api/auth/login") state = "authenticated";
		if (input === "/api/setup/status") payload = { isConfigured: true };
		else if (input === "/api/auth/session") {
			status = state === "unavailable" ? 503 : state === "unauthorized" ? 401 : 200;
			payload =
				state === "expired"
					? { isAuthenticated: false, expiresAt: null, csrfToken: null }
					: {
							isAuthenticated: true,
							expiresAt: "2099-01-01T00:00:00Z",
							csrfToken: "synthetic-csrf"
						};
		} else if (input.includes("/snapshot")) {
			payload = {
				skillId,
				revisionId: "synthetic-revision",
				name: "Synthetic skill",
				isTombstone: false,
				files: [textFile("SKILL.md", "initial content")]
			};
		} else if (input.endsWith("/history")) payload = { skillId, revisions: [] };
		else {
			payload = {
				skill: {
					skillId,
					name: "Synthetic skill",
					revisionId: "synthetic-revision",
					isDeleted: false,
					updatedAt: "2026-10-03T00:00:00Z",
					description: ""
				},
				files: [],
				provenance: null
			};
		}
		return { ok: status === 200, status, json: async () => payload };
	});
	vi.stubGlobal("fetch", fetchMock);
	const client = new QueryClient({
		defaultOptions: { queries: { retry: false, refetchOnWindowFocus: false } }
	});
	render(
		<QueryClientProvider client={client}>
			<MemoryRouter initialEntries={[`/skills/${skillId}`]}>
				<AppRoutes />
			</MemoryRouter>
		</QueryClientProvider>
	);
	// Find the mock by label, because a role query scans the whole page again on every change while it loads.
	// The first test also renders the lazy page for the first time, which can take over a second on a busy machine.
	const editor = await screen.findByLabelText("Draft file", undefined, { timeout: 5000 });
	await waitFor(() => expect(transport.reconnected).toBeTypeOf("function"));
	await waitFor(() => expect(client.getQueryState(["auth-session"])?.fetchStatus).toBe("idle"));
	const user = userEvent.setup();
	await user.clear(editor);
	await user.paste("unsaved draft");
	return {
		client,
		editor,
		user,
		setState: (value: SessionState) => {
			state = value;
		}
	};
}

it.each(["unavailable", "offline"] as const)(
	"recovers after %s session checks on transport reconnect without losing the draft",
	async failure => {
		const fixture = await openDirtyEditor();
		fixture.setState(failure);
		await act(async () => transport.reconnecting?.());
		await screen.findByRole("button", { name: failure === "offline" ? "Retry now" : "Retry session check" });
		expect(screen.queryByRole("dialog", { name: "Session expired" })).not.toBeInTheDocument();
		expect(fixture.editor.closest("[inert]")).toBeNull();
		expect(fixture.editor).toHaveValue("unsaved draft");
		fixture.setState("authenticated");
		await act(async () => transport.reconnected?.());
		await waitFor(() => expect(screen.queryByRole("button", { name: "Retry session check" })).not.toBeInTheDocument());
		expect(fixture.client.getQueryState(["auth-session"])?.status).toBe("success");
		expect(screen.getByRole("textbox", { name: "Draft file" })).toBe(fixture.editor);
		expect(fixture.editor).toHaveValue("unsaved draft");
	}
);

it.each(["expired", "unauthorized"] as const)(
	"keeps a shared skill draft open behind the login screen after an actual %s session",
	async failure => {
		const fixture = await openDirtyEditor();
		fixture.setState(failure);
		await endSession();
		expect(screen.getByRole("heading", { name: "Sign in to Skillhold" })).toBeInTheDocument();
		expect(screen.getByText(/Your session expired/)).toBeInTheDocument();
		expect(screen.getByLabelText("Owner password")).toHaveFocus();
		expect(fixture.editor.closest("[hidden]")).not.toBeNull();
		expect(fixture.editor.closest("[inert]")).not.toBeNull();
		fixture.setState("offline");
		await act(async () => transport.reconnected?.());
		await waitFor(() => expect(fixture.client.getQueryState(["auth-session"])?.status).toBe("error"));
		expect(sessionExpiredScreen()).toBeInTheDocument();
		fixture.setState(failure);
		await signBackIn(fixture.user);
		expect(screen.getByRole("textbox", { name: "Draft file" })).toBe(fixture.editor);
		expect(fixture.editor).toHaveValue("unsaved draft");
		expect(fixture.editor).toHaveFocus();
	}
);

it("keeps the typed name in an open rename dialog of a shared skill after signing back in", async () => {
	const fixture = await openDirtyEditor();
	await fixture.user.click(screen.getByRole("button", { name: "Skill actions" }));
	await fixture.user.click(screen.getByRole("button", { name: "Rename" }));
	const name = screen.getByRole("textbox", { name: "Skill name" });
	await fixture.user.clear(name);
	await fixture.user.type(name, "half-typed-name");
	fixture.setState("expired");
	await endSession();
	await signBackIn(fixture.user);
	expect(screen.getByRole("textbox", { name: "Skill name" })).toBe(name);
	expect(name).toHaveValue("half-typed-name");
});

it("offers one connection retry and refetches authentication when the browser returns online", async () => {
	const fixture = await openDirtyEditor();
	fixture.setState("offline");
	await act(async () => transport.reconnecting?.());
	const retry = await screen.findByRole("button", { name: "Retry now" });
	fixture.setState("authenticated");
	await fixture.user.click(retry);
	await waitFor(() => expect(screen.queryByRole("button", { name: "Retry session check" })).not.toBeInTheDocument());
	fixture.setState("unavailable");
	await act(async () => transport.reconnecting?.());
	await screen.findByRole("button", { name: "Retry session check" });
	fixture.setState("authenticated");
	await act(async () => window.dispatchEvent(new Event("online")));
	await waitFor(() => expect(screen.queryByRole("button", { name: "Retry session check" })).not.toBeInTheDocument());
	expect(fixture.editor).toHaveValue("unsaved draft");
});

it("rechecks authentication when a delayed initial connection succeeds", async () => {
	let completeStart: (() => void) | undefined;
	transport.start.mockImplementationOnce(
		() =>
			new Promise<void>(resolve => {
				completeStart = resolve;
			})
	);
	const fixture = await openDirtyEditor();
	fixture.setState("unavailable");
	await act(async () => completeStart?.());
	await screen.findByRole("button", { name: "Retry session check" });
	expect(screen.queryByRole("dialog", { name: "Session expired" })).not.toBeInTheDocument();
	fixture.setState("authenticated");
	await act(async () => window.dispatchEvent(new Event("online")));
	await waitFor(() => expect(screen.queryByRole("button", { name: "Retry session check" })).not.toBeInTheDocument());
	expect(screen.getByRole("textbox", { name: "Draft file" })).toBe(fixture.editor);
	expect(fixture.editor).toHaveValue("unsaved draft");
});

async function openLocalSkillPage(route = "/devices/synthetic-device/local/synthetic-local") {
	let offline = false;
	let deviceFailure = false;
	let expired = false;
	let reads = 0;
	const now = new Date().toISOString();
	const device = {
		deviceId: "synthetic-device",
		name: "Synthetic computer",
		platform: "Linux",
		agentVersion: "1",
		state: "online",
		negotiatedProtocol: 1,
		capabilities: [],
		createdAt: now,
		lastSeenAt: now,
		revokedAt: null
	};
	const local = {
		skillId: "synthetic-local",
		name: "Synthetic local skill",
		revisionId: "synthetic-local-revision",
		kind: "personal",
		status: "available",
		relationship: "independent"
	};
	vi.stubGlobal(
		"fetch",
		vi.fn(async (input: string, init?: RequestInit) => {
			if (offline) throw new TypeError("Synthetic disconnected transport");
			if (input === "/api/setup/status") return Response.json({ isConfigured: true });
			if (input === "/api/auth/login") {
				expired = false;
				return new Response(null, { status: 204 });
			}
			if (input === "/api/auth/session")
				return Response.json(
					expired
						? { isAuthenticated: false, expiresAt: null, csrfToken: null }
						: { isAuthenticated: true, expiresAt: "2099-01-01T00:00:00Z", csrfToken: "synthetic-csrf" }
				);
			if (input === "/api/bootstrap")
				return Response.json({
					serverVersion: "1",
					protocol: { minimum: 1, maximum: 1, preferred: 1 },
					capabilities: [],
					isDevelopment: false
				});
			if (input === "/api/devices")
				return deviceFailure
					? new Response("", { status: 503 })
					: Response.json({ devices: [device], pairings: [] });
			if (input.endsWith("/local-commands") && init?.method === "POST") {
				reads++;
				return Response.json({
					status: "ok",
					name: local.name,
					revisionId: local.revisionId,
					files: [textFile("SKILL.md", "local content")]
				});
			}
			if (input.includes("/deployment"))
				return Response.json({ targets: [], desired: [], observed: [], localSkills: [local], lastReportedAt: now });
			if (input.startsWith("/api/library/skills?"))
				return Response.json({
					skills: [
						{
							skillId: "synthetic-shared",
							name: "Synthetic shared skill",
							isDeleted: false,
							isShared: true
						}
					]
				});
			if (input === "/api/library/conflicts") return Response.json({ conflicts: [] });
			if (input === "/api/releases") return Response.json({ releases: [] });
			if (input === "/api/updates") return Response.json({ jobs: [] });
			throw new Error(`Unexpected synthetic endpoint: ${input}`);
		})
	);
	const client = new QueryClient({ defaultOptions: { queries: { retry: false, refetchOnWindowFocus: false } } });
	render(
		<QueryClientProvider client={client}>
			<MemoryRouter initialEntries={[route]}>
				<AppRoutes />
			</MemoryRouter>
		</QueryClientProvider>
	);
	await waitFor(() => expect(transport.reconnected).toBeTypeOf("function"));
	await waitFor(() => expect(client.isFetching()).toBe(0));
	return {
		client,
		getReads: () => reads,
		setOffline: (value: boolean) => {
			offline = value;
		},
		setDeviceFailure: (value: boolean) => {
			deviceFailure = value;
		},
		expire: () => {
			expired = true;
		}
	};
}

it("shows one outage banner, retains the local draft and recovers metadata without rereading local files", async () => {
	const fixture = await openLocalSkillPage();
	const user = userEvent.setup();
	const editor = await screen.findByLabelText("Draft file");
	await user.clear(editor);
	await user.paste("local unsaved draft");
	fixture.setOffline(true);
	await act(async () => {
		transport.reconnecting?.();
		await fixture.client.invalidateQueries({ queryKey: ["devices"] });
		await fixture.client.invalidateQueries({ queryKey: ["deployment"] });
	});
	await screen.findByRole("button", { name: "Retry now" });
	expect(screen.getAllByText(/Connection lost/)).toHaveLength(1);
	expect(screen.queryAllByRole("alert")).toHaveLength(0);
	expect(screen.queryByRole("button", { name: "Retry session check" })).not.toBeInTheDocument();
	expect(screen.queryByRole("dialog")).not.toBeInTheDocument();
	expect(screen.getByRole("heading", { name: "Synthetic local skill" })).toBeInTheDocument();
	expect(screen.getByRole("button", { name: "Save" })).toBeDisabled();
	await user.click(screen.getByRole("button", { name: "Skill actions" }));
	expect(screen.getByRole("button", { name: /^Reload from / })).toBeDisabled();
	await user.keyboard("{Escape}");
	expect(screen.getByRole("button", { name: "Sign out" })).toBeDisabled();
	expect(screen.getByText(/Last seen/)).toBeInTheDocument();
	expect(editor).not.toHaveAttribute("readonly");
	await user.type(editor, " continued offline");
	fixture.setOffline(false);
	await user.click(screen.getByRole("button", { name: "Retry now" }));
	await waitFor(() => expect(screen.getByRole("button", { name: "Save" })).toBeEnabled());
	expect(screen.getByRole("textbox", { name: "Draft file" })).toBe(editor);
	expect(editor).toHaveValue("local unsaved draft continued offline");
	expect(fixture.getReads()).toBe(1);
	expect(fixture.client.getQueryState(["devices"])?.status).toBe("success");
	expect(fixture.client.getQueryState(["deployment", "synthetic-device"])?.status).toBe("success");
	expect(screen.queryAllByRole("alert")).toHaveLength(0);
	await act(async () => transport.reconnected?.());
	await screen.findByText("Connection restored.");
});

it("keeps unsaved edits to a device skill after signing back in, without rereading the device", async () => {
	const fixture = await openLocalSkillPage();
	const user = userEvent.setup();
	const editor = await screen.findByLabelText("Draft file");
	await user.clear(editor);
	await user.paste("local unsaved draft");
	fixture.expire();
	await endSession();
	await signBackIn(user);
	expect(screen.getByRole("textbox", { name: "Draft file" })).toBe(editor);
	expect(editor).toHaveValue("local unsaved draft");
	expect(screen.getByRole("button", { name: "Save" })).toBeEnabled();
	expect(fixture.getReads()).toBe(1);
});

it("keeps the typed name in an open rename dialog of a device skill after signing back in", async () => {
	const fixture = await openLocalSkillPage();
	const user = userEvent.setup();
	await screen.findByLabelText("Draft file");
	await user.click(screen.getByRole("button", { name: "Skill actions" }));
	await user.click(screen.getByRole("button", { name: "Rename" }));
	const name = screen.getByRole("textbox", { name: "Skill name" });
	await user.clear(name);
	await user.type(name, "half-typed-name");
	fixture.expire();
	await endSession();
	await signBackIn(user);
	expect(screen.getByRole("textbox", { name: "Skill name" })).toBe(name);
	expect(name).toHaveValue("half-typed-name");
});

it("keeps the open New skill dialog and what was typed in it after signing back in", async () => {
	const fixture = await openLocalSkillPage("/");
	const user = userEvent.setup();
	await user.click(await screen.findByRole("button", { name: "New skill" }));
	const name = screen.getByRole("textbox", { name: "Name" });
	const description = screen.getByRole("textbox", { name: "Description" });
	await user.type(name, "synthetic-new-skill");
	await user.type(description, "Half-written description");
	fixture.expire();
	await endSession();
	await signBackIn(user);
	expect(screen.getByRole("dialog", { name: "New skill" })).toContainElement(name);
	expect(name).toHaveValue("synthetic-new-skill");
	expect(description).toHaveValue("Half-written description");
});

it("retains shared and local Library rows after every backing query loses its connection", async () => {
	const fixture = await openLocalSkillPage("/");
	await screen.findByRole("link", { name: "Synthetic shared skill" });
	await screen.findByRole("link", { name: "Synthetic local skill" });
	fixture.setOffline(true);
	await act(async () => {
		await fixture.client.invalidateQueries();
	});
	await screen.findByRole("button", { name: "Retry now" });
	expect(screen.getByRole("link", { name: "Synthetic shared skill" })).toBeInTheDocument();
	expect(screen.getByRole("link", { name: "Synthetic local skill" })).toBeInTheDocument();
	expect(screen.queryAllByRole("alert")).toHaveLength(0);
	expect(screen.getAllByText(/Connection lost/)).toHaveLength(1);
});

it("keeps cached device status visible while disabling revocation", async () => {
	const fixture = await openLocalSkillPage("/devices");
	await screen.findByRole("heading", { name: "Synthetic computer" });
	fixture.setOffline(true);
	await act(async () => {
		await fixture.client.invalidateQueries();
	});
	await screen.findByRole("button", { name: "Retry now" });
	expect(screen.getByRole("heading", { name: "Synthetic computer" })).toBeInTheDocument();
	expect(screen.queryByText(/On this computer/)).not.toBeInTheDocument();
	await userEvent.click(screen.getByRole("button", { name: /Actions for/ }));
	expect(screen.getByRole("button", { name: "Revoke" })).toBeDisabled();
	expect(screen.getByRole("button", { name: /Last seen/ })).toBeInTheDocument();
	expect(screen.queryAllByRole("alert")).toHaveLength(0);
});

it("keeps HTTP failures visible and actions enabled during a socket-only interruption", async () => {
	const fixture = await openLocalSkillPage();
	await screen.findByLabelText("Draft file");
	fixture.setDeviceFailure(true);
	await act(async () => {
		transport.reconnecting?.();
		await fixture.client.invalidateQueries({ queryKey: ["devices"] });
	});
	await screen.findByText("Live updates interrupted. Reconnecting…");
	expect(screen.getByRole("alert")).toHaveTextContent("HTTP 503");
	await userEvent.click(screen.getByRole("button", { name: "Skill actions" }));
	expect(screen.getByRole("button", { name: /^Reload from / })).toBeEnabled();
	expect(screen.getByRole("button", { name: "Sign out" })).toBeEnabled();
	expect(screen.queryByRole("button", { name: "Retry now" })).not.toBeInTheDocument();
});
