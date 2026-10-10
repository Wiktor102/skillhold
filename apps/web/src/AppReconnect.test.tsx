import "fake-indexeddb/auto";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { act, cleanup, render, screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { MemoryRouter } from "react-router-dom";
import { afterEach, beforeEach, expect, it, vi } from "vitest";
import { AppRoutes } from "./App";
import type { SkillFilesEditorProps } from "./components/SkillFilesEditor";
import { textFile, writeDraft } from "./editor/files";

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

async function openDirtyEditor() {
	let state: SessionState = "authenticated";
	const fetchMock = vi.fn(async (input: string) => {
		let payload: unknown;
		let status = 200;
		if (input === "/api/setup/status") payload = { isConfigured: true };
		else if (input === "/api/auth/session") {
			if (state === "offline") throw new TypeError("Synthetic disconnected transport");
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
					description: "",
					validationStatus: "valid"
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
	const editor = await screen.findByRole("textbox", { name: "Draft file" });
	await waitFor(() => expect(transport.reconnected).toBeTypeOf("function"));
	await waitFor(() => expect(client.getQueryState(["auth-session"])?.fetchStatus).toBe("idle"));
	const user = userEvent.setup();
	await user.clear(editor);
	await user.type(editor, "unsaved draft");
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
		await screen.findByRole("button", { name: "Retry session check" });
		expect(screen.queryByRole("dialog", { name: "Sign in again" })).not.toBeInTheDocument();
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
	"keeps the draft locked after an actual %s session, including later transient errors",
	async failure => {
		const fixture = await openDirtyEditor();
		fixture.setState(failure);
		await act(async () => transport.reconnecting?.());
		await screen.findByRole("dialog", { name: "Sign in again" });
		expect(fixture.editor.closest("[inert]")).not.toBeNull();
		expect(fixture.editor).toHaveValue("unsaved draft");
		fixture.setState("offline");
		await act(async () => transport.reconnected?.());
		await waitFor(() => expect(fixture.client.getQueryState(["auth-session"])?.status).toBe("error"));
		expect(screen.getByRole("dialog", { name: "Sign in again" })).toBeInTheDocument();
		expect(fixture.editor).toHaveValue("unsaved draft");
		fixture.setState("authenticated");
		await act(async () => window.dispatchEvent(new Event("online")));
		await waitFor(() => expect(screen.queryByRole("dialog", { name: "Sign in again" })).not.toBeInTheDocument());
		expect(screen.getByRole("textbox", { name: "Draft file" })).toBe(fixture.editor);
		expect(fixture.editor).toHaveValue("unsaved draft");
	}
);

it("offers a session retry and refetches authentication when the browser returns online", async () => {
	const fixture = await openDirtyEditor();
	fixture.setState("offline");
	await act(async () => transport.reconnecting?.());
	const retry = await screen.findByRole("button", { name: "Retry session check" });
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
	expect(screen.queryByRole("dialog", { name: "Sign in again" })).not.toBeInTheDocument();
	fixture.setState("authenticated");
	await act(async () => window.dispatchEvent(new Event("online")));
	await waitFor(() => expect(screen.queryByRole("button", { name: "Retry session check" })).not.toBeInTheDocument());
	expect(screen.getByRole("textbox", { name: "Draft file" })).toBe(fixture.editor);
	expect(fixture.editor).toHaveValue("unsaved draft");
});

it("contains keyboard focus during reauthentication and restores editor focus", async () => {
	const fixture = await openDirtyEditor();
	fixture.editor.focus();
	fixture.setState("expired");
	await act(async () => transport.reconnecting?.());
	const password = await screen.findByLabelText("Owner password");
	expect(password).toHaveFocus();
	await fixture.user.tab({ shift: true });
	expect(screen.getByRole("button", { name: /^Sign in$/ })).toHaveFocus();
	await fixture.user.tab();
	expect(password).toHaveFocus();
	fixture.setState("authenticated");
	await act(async () => transport.reconnected?.());
	await waitFor(() => expect(screen.queryByRole("dialog", { name: "Sign in again" })).not.toBeInTheDocument());
	expect(fixture.editor).toHaveFocus();
	expect(fixture.editor).toHaveValue("unsaved draft");
});
