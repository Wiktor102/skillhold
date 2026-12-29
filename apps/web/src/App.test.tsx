import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { act, render, screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { MemoryRouter } from "react-router-dom";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { AppRoutes } from "./App";
import type { DeviceListResponse } from "./api/devices";
vi.mock("./hooks/useDashboardEvents", () => ({ useDashboardEvents: () => "connected" }));

const pairing = {
	pairingId: "pairing-1",
	name: "Travel laptop",
	platform: "linux-x64",
	agentVersion: "0.1.0-dev",
	displayCode: "ABCD-1234",
	negotiatedProtocol: 2,
	capabilities: ["agent.sync"],
	createdAt: "2026-09-22T04:00:00Z",
	expiresAt: "2026-09-22T05:00:00Z",
	state: "pending"
};

const device = {
	deviceId: "device-1",
	name: "Office desktop",
	platform: "windows-x64",
	agentVersion: "0.1.0-dev",
	state: "approved",
	negotiatedProtocol: 2,
	capabilities: ["agent.sync"],
	createdAt: "2026-09-20T04:00:00Z",
	lastSeenAt: "2026-09-22T04:30:00Z",
	revokedAt: null
};

const sessionResponse = {
	isAuthenticated: true,
	expiresAt: "2026-09-22T06:00:00Z",
	csrfToken: "csrf-fixture-token"
};

function response(payload: unknown, status = 200) {
	return {
		ok: status >= 200 && status < 300,
		status,
		statusText: status === 503 ? "Service Unavailable" : "",
		json: async () => payload
	};
}

function renderRoute(initialEntry = "/") {
	const queryClient = new QueryClient({
		defaultOptions: {
			queries: { retry: false, refetchOnWindowFocus: false }
		}
	});

	return render(
		<QueryClientProvider client={queryClient}>
			<MemoryRouter initialEntries={[initialEntry]}>
				<AppRoutes />
			</MemoryRouter>
		</QueryClientProvider>
	);
}

function getRequestOptions(fetchMock: ReturnType<typeof vi.fn>, endpoint: string, method?: string) {
	const call = fetchMock.mock.calls.find(([input, init]) => {
		const requestMethod = init?.method ?? "GET";
		return String(input) === endpoint && (method === undefined || requestMethod === method);
	});

	expect(call).toBeDefined();
	return call?.[1] as RequestInit;
}

describe("web shell authentication and device routes", () => {
	beforeEach(() => {
		vi.unstubAllGlobals();
	});

	afterEach(() => {
		vi.restoreAllMocks();
		vi.unstubAllGlobals();
	});

	it("gates an unconfigured server on the setup form and moves to sign in after setup", async () => {
		let isConfigured = false;
		const fetchMock = vi.fn();
		fetchMock.mockImplementation((input: string, init?: RequestInit) => {
			const method = init?.method ?? "GET";
			if (input === "/api/setup/status") {
				return Promise.resolve(response({ isConfigured }));
			}

			if (input === "/api/setup" && method === "POST") {
				isConfigured = true;
				return Promise.resolve(response(null, 204));
			}

			if (input === "/api/auth/session") {
				return Promise.resolve(response({ isAuthenticated: false, expiresAt: null, csrfToken: null }));
			}

			if (String(input).startsWith("/api/library/skills")) return Promise.resolve(response({ skills: [] }));
			if (String(input).includes("/deployment"))
				return Promise.resolve(
					response({
						targets: [],
						localSkills: [],
						desired: [],
						observed: [],
						lastReportedAt: null
					})
				);
			return Promise.resolve(response({}));
		});
		vi.stubGlobal("fetch", fetchMock);

		const user = userEvent.setup();
		renderRoute();

		expect(await screen.findByRole("heading", { name: "Set up Skillhold" })).toBeInTheDocument();
		await user.click(screen.getByLabelText("Bootstrap secret"));
		await user.paste("fixture-bootstrap-secret");
		await user.type(screen.getByLabelText("Owner password"), "fixture pass");
		await user.click(screen.getByRole("button", { name: "Create account" }));

		expect(await screen.findByRole("heading", { name: "Sign in to Skillhold" })).toBeInTheDocument();
		const setupOptions = getRequestOptions(fetchMock, "/api/setup", "POST");
		expect(setupOptions.credentials).toBe("same-origin");
		expect(JSON.parse(String(setupOptions.body))).toEqual({
			bootstrapSecret: "fixture-bootstrap-secret",
			password: "fixture pass"
		});
		expect((setupOptions.headers as Record<string, string>)["X-Skillhold-Bootstrap"]).toBe("fixture-bootstrap-secret");
	});

	it("logs in with a real session request and renders the authenticated library shell", async () => {
		let isAuthenticated = false;
		const fetchMock = vi.fn();
		fetchMock.mockImplementation((input: string, init?: RequestInit) => {
			const method = init?.method ?? "GET";
			if (input === "/api/setup/status") {
				return Promise.resolve(response({ isConfigured: true }));
			}

			if (input === "/api/auth/session") {
				return Promise.resolve(
					response(
						isAuthenticated ? sessionResponse : { isAuthenticated: false, expiresAt: null, csrfToken: null }
					)
				);
			}

			if (input === "/api/auth/login" && method === "POST") {
				isAuthenticated = true;
				return Promise.resolve(response(null, 204));
			}

			if (String(input).startsWith("/api/library/skills")) return Promise.resolve(response({ skills: [] }));
			if (String(input).includes("/deployment"))
				return Promise.resolve(
					response({
						targets: [],
						localSkills: [],
						desired: [],
						observed: [],
						lastReportedAt: null
					})
				);
			return Promise.resolve(response({}));
		});
		vi.stubGlobal("fetch", fetchMock);

		const user = userEvent.setup();
		renderRoute();

		expect(await screen.findByRole("heading", { name: "Sign in to Skillhold" })).toBeInTheDocument();
		await user.type(screen.getByLabelText("Owner password"), "correct fixture password");
		await user.click(screen.getByRole("button", { name: "Sign in" }));

		expect(await screen.findByRole("heading", { name: "Library" })).toBeInTheDocument();
		expect(await screen.findByText(/No skills/)).toBeInTheDocument();
		expect(screen.queryByRole("link", { name: "Skillhold home" })).not.toBeInTheDocument();
		expect(screen.getByText("Skillhold")).toBeInTheDocument();
		expect(screen.getByRole("img", { name: "Skillhold mark" })).toBeInTheDocument();
		const loginOptions = getRequestOptions(fetchMock, "/api/auth/login", "POST");
		expect(loginOptions.credentials).toBe("same-origin");
		expect(JSON.parse(String(loginOptions.body))).toEqual({ password: "correct fixture password" });
	});

	it("renders the real shared library empty state after authentication", async () => {
		const fetchMock = vi.fn(async (input: string) => {
			if (input === "/api/setup/status") return response({ isConfigured: true });
			if (input === "/api/auth/session") return response(sessionResponse);
			if (input === "/api/devices") return response({ devices: [], pairings: [] });
			if (input.startsWith("/api/library/skills")) return response({ skills: [] });
			return response({});
		});
		vi.stubGlobal("fetch", fetchMock);
		renderRoute();
		expect(await screen.findByText(/No skills/)).toBeInTheDocument();
		expect(screen.getByRole("link", { name: "Pair a device for local use" })).toHaveAttribute("href", "/devices");
		await userEvent.click(screen.getByRole("button", { name: "Create skill or import ZIP" }));
		expect(screen.getByRole("textbox", { name: "Name" })).toHaveFocus();
		await userEvent.click(screen.getByRole("button", { name: "Import a ZIP" }));
		expect(screen.getByLabelText("ZIP file")).toBeInTheDocument();
		expect(screen.getByRole("button", { name: "More Library options" })).toBeInTheDocument();
		expect(getRequestOptions(fetchMock, "/api/auth/session").credentials).toBe("same-origin");
		expect(getRequestOptions(fetchMock, "/api/library/skills?includeDeleted=true").credentials).toBe("same-origin");
	});

	it("shows installed versions separately from catalog releases and links to device updates", async () => {
		vi.stubGlobal(
			"fetch",
			vi.fn(async (input: string) => {
				if (input === "/api/setup/status") return response({ isConfigured: true });
				if (input === "/api/auth/session") return response(sessionResponse);
				if (input === "/api/bootstrap")
					return response({
						serverVersion: "1.2.3",
						protocol: { minimum: 1, maximum: 1, preferred: 1 },
						capabilities: []
					});
				if (input === "/api/devices")
					return response({
						devices: [
							device,
							{ ...device, deviceId: "other", name: "Laptop", agentVersion: " " },
							{ ...device, deviceId: "old", name: "Retired", state: "revoked" }
						],
						pairings: []
					});
				if (input === "/api/releases") return response({ isConfigured: true, releases: [{ version: "1.3.0" }] });
				return response({});
			})
		);
		renderRoute("/updates");
		expect(await screen.findByRole("link", { name: "Updates" })).toHaveAttribute("aria-current", "page");
		expect(await screen.findByText("1.2.3")).toBeInTheDocument();
		expect(await screen.findByText(device.agentVersion)).toBeInTheDocument();
		expect(screen.getByText("Unknown")).toBeInTheDocument();
		expect(screen.queryByText("Retired")).not.toBeInTheDocument();
		expect(await screen.findByText("Catalog configured")).toBeInTheDocument();
		expect(screen.queryByText("1.3.0")).not.toBeInTheDocument();
		const dashboard = screen.getByText(/Devices · Dashboard/);
		await userEvent.click(dashboard);
		expect(dashboard.parentElement?.querySelector("a[href='/devices']")).toBeVisible();
	});

	it("keeps upgrade steps available when version and catalog requests fail", async () => {
		vi.stubGlobal(
			"fetch",
			vi.fn(async (input: string) => {
				if (input === "/api/setup/status") return response({ isConfigured: true });
				if (input === "/api/auth/session") return response(sessionResponse);
				return response({}, 403);
			})
		);
		renderRoute("/updates");
		expect(await screen.findByText("Unknown")).toBeInTheDocument();
		expect(await screen.findByText(/Couldn’t refresh device versions/)).toBeInTheDocument();
		expect(await screen.findByText("Catalog status unknown")).toBeInTheDocument();
		await userEvent.click(screen.getByText("Linux · systemd"));
		expect(screen.getByText(/systemctl status skillhold-agent/)).toBeVisible();
		expect(screen.getByText(/systemctl --user status skillhold-agent/)).toBeVisible();
	});

	it("approves a pending pairing and sends the session CSRF token", async () => {
		let devices: DeviceListResponse = { devices: [], pairings: [pairing] };
		const fetchMock = vi.fn();
		fetchMock.mockImplementation((input: string, init?: RequestInit) => {
			const method = init?.method ?? "GET";
			if (input === "/api/setup/status") {
				return Promise.resolve(response({ isConfigured: true }));
			}

			if (input === "/api/auth/session") {
				return Promise.resolve(response(sessionResponse));
			}

			if (input === "/api/devices" && method === "GET") {
				return Promise.resolve(response(devices));
			}

			if (input === "/api/pairings/pairing-1/approve" && method === "POST") {
				devices = { devices: [device], pairings: [] };
				return Promise.resolve(response(null, 204));
			}

			if (String(input).startsWith("/api/library/skills")) return Promise.resolve(response({ skills: [] }));
			if (String(input).includes("/deployment"))
				return Promise.resolve(
					response({
						targets: [],
						localSkills: [],
						desired: [],
						observed: [],
						lastReportedAt: null
					})
				);
			return Promise.resolve(response({}));
		});
		vi.stubGlobal("fetch", fetchMock);

		const user = userEvent.setup();
		renderRoute("/devices");

		expect(await screen.findByText("ABCD-1234")).toBeInTheDocument();
		expect(screen.getByText("Travel laptop")).toBeInTheDocument();
		await user.click(screen.getByRole("button", { name: "Codes match" }));

		expect(await screen.findByText("Office desktop")).toBeInTheDocument();
		const approveOptions = getRequestOptions(fetchMock, "/api/pairings/pairing-1/approve", "POST");
		expect(approveOptions.credentials).toBe("same-origin");
		expect((approveOptions.headers as Record<string, string>)["X-CSRF-Token"]).toBe("csrf-fixture-token");
	});

	it("shows credential expiry and identifies which computer a recovery request belongs to", async () => {
		const expired = { ...device, credentialExpiresAt: "2020-01-01T00:00:00Z" };
		const nearExpiry = {
			...device,
			deviceId: "fixture-travel",
			name: "Travel laptop",
			credentialExpiresAt: new Date(Date.now() + 2 * 24 * 60 * 60 * 1000).toISOString()
		};
		vi.stubGlobal(
			"fetch",
			vi.fn(async (input: string) => {
				if (input === "/api/setup/status") return response({ isConfigured: true });
				if (input === "/api/auth/session") return response(sessionResponse);
				if (input === "/api/devices")
					return response({
						devices: [expired, nearExpiry],
						pairings: [{ ...pairing, recoverDeviceId: device.deviceId }]
					});
				return response({});
			})
		);
		renderRoute("/devices");

		expect(await screen.findByText(/Reconnect Office desktop/)).toBeInTheDocument();
		await userEvent.click(screen.getByText("Needs to reconnect"));
		expect(screen.getByRole("dialog")).toHaveTextContent("ABCD-1234");
		expect(screen.getByRole("dialog")).toHaveTextContent("Codes match");
		expect(screen.getByText(/Expires soon/)).toBeInTheDocument();
	});

	it("rejects a pending pairing through the owner endpoint", async () => {
		const fetchMock = vi.fn();
		fetchMock.mockImplementation((input: string, init?: RequestInit) => {
			const method = init?.method ?? "GET";
			if (input === "/api/setup/status") {
				return Promise.resolve(response({ isConfigured: true }));
			}

			if (input === "/api/auth/session") {
				return Promise.resolve(response(sessionResponse));
			}

			if (input === "/api/devices" && method === "GET") {
				return Promise.resolve(response({ devices: [], pairings: [pairing] }));
			}

			if (input === "/api/pairings/pairing-1/reject" && method === "POST") {
				return Promise.resolve(response(null, 204));
			}

			if (String(input).startsWith("/api/library/skills")) return Promise.resolve(response({ skills: [] }));
			if (String(input).includes("/deployment"))
				return Promise.resolve(
					response({
						targets: [],
						localSkills: [],
						desired: [],
						observed: [],
						lastReportedAt: null
					})
				);
			return Promise.resolve(response({}));
		});
		vi.stubGlobal("fetch", fetchMock);

		const user = userEvent.setup();
		renderRoute("/devices");

		expect(await screen.findByText("Travel laptop")).toBeInTheDocument();
		await user.click(screen.getByRole("button", { name: "Reject" }));
		const rejectOptions = getRequestOptions(fetchMock, "/api/pairings/pairing-1/reject", "POST");
		expect(rejectOptions.credentials).toBe("same-origin");
		expect((rejectOptions.headers as Record<string, string>)["X-CSRF-Token"]).toBe("csrf-fixture-token");
	});

	it("revokes an enrolled device, logs out with CSRF, and reports device failures", async () => {
		let isAuthenticated = true;
		const fetchMock = vi.fn();
		fetchMock.mockImplementation((input: string, init?: RequestInit) => {
			const method = init?.method ?? "GET";
			if (input === "/api/setup/status") {
				return Promise.resolve(response({ isConfigured: true }));
			}

			if (input === "/api/auth/session") {
				return Promise.resolve(
					response(
						isAuthenticated ? sessionResponse : { isAuthenticated: false, expiresAt: null, csrfToken: null }
					)
				);
			}

			if (input === "/api/devices" && method === "GET") {
				return Promise.resolve(response({ devices: [device], pairings: [] }));
			}

			if (input === "/api/devices/device-1/revoke" && method === "POST") {
				return Promise.resolve(response(null, 204));
			}

			if (input === "/api/auth/logout" && method === "POST") {
				isAuthenticated = false;
				return Promise.resolve(response(null, 204));
			}

			if (String(input).startsWith("/api/library/skills")) return Promise.resolve(response({ skills: [] }));
			if (String(input).includes("/deployment"))
				return Promise.resolve(
					response({
						targets: [],
						localSkills: [],
						desired: [],
						observed: [],
						lastReportedAt: null
					})
				);
			return Promise.resolve(response({}));
		});
		vi.stubGlobal("fetch", fetchMock);

		const user = userEvent.setup();
		renderRoute("/devices");

		expect(await screen.findByText("Office desktop")).toBeInTheDocument();
		await user.click(screen.getByRole("button", { name: /Actions for/ }));
		await user.click(screen.getByText("Revoke"));
		expect(fetchMock.mock.calls.some(c => c[0] === "/api/devices/device-1/revoke")).toBe(false);
		await user.click(screen.getByText("Revoke access"));
		expect(getRequestOptions(fetchMock, "/api/devices/device-1/revoke", "POST").credentials).toBe("same-origin");

		await user.click(screen.getByRole("button", { name: "Sign out" }));
		expect(await screen.findByRole("heading", { name: "Sign in to Skillhold" })).toBeInTheDocument();
		const logoutOptions = getRequestOptions(fetchMock, "/api/auth/logout", "POST");
		expect((logoutOptions.headers as Record<string, string>)["X-CSRF-Token"]).toBe("csrf-fixture-token");
	});

	it("explains a failed devices request and offers a real retry", async () => {
		let shouldFail = true;
		const fetchMock = vi.fn();
		fetchMock.mockImplementation((input: string) => {
			if (input === "/api/setup/status") {
				return Promise.resolve(response({ isConfigured: true }));
			}

			if (input === "/api/auth/session") {
				return Promise.resolve(response(sessionResponse));
			}

			if (input === "/api/devices") {
				if (shouldFail) {
					shouldFail = false;
					return Promise.resolve(response(null, 503));
				}

				return Promise.resolve(response({ devices: [], pairings: [] }));
			}

			if (String(input).startsWith("/api/library/skills")) return Promise.resolve(response({ skills: [] }));
			if (String(input).includes("/deployment"))
				return Promise.resolve(
					response({
						targets: [],
						localSkills: [],
						desired: [],
						observed: [],
						lastReportedAt: null
					})
				);
			return Promise.resolve(response({}));
		});
		vi.stubGlobal("fetch", fetchMock);

		const user = userEvent.setup();
		renderRoute("/devices");

		const alert = await screen.findByRole("alert");
		expect(alert).toHaveTextContent("Devices unavailable");
		expect(alert).toHaveTextContent("HTTP 503");
		await user.click(screen.getByRole("button", { name: "Try again" }));
		expect(await screen.findByText(/Add your first device/)).toBeInTheDocument();
		expect(screen.getByText("Add device")).toBeInTheDocument();
	});
	it("refetches retained domain queries when another tab restores the owner session", async () => {
		let authenticated = true;
		let csrfToken = "first-session-token";
		let devicesCalls = 0;
		let broadcastMessage: (() => void) | null = null;
		vi.stubGlobal(
			"BroadcastChannel",
			class {
				set onmessage(handler: () => void) {
					broadcastMessage = handler;
				}
				close() {}
				postMessage() {}
			}
		);
		const fetchMock = vi.fn(async (input: string) => {
			if (input === "/api/setup/status") return response({ isConfigured: true });
			if (input === "/api/auth/session")
				return response(
					authenticated
						? { ...sessionResponse, csrfToken }
						: { isAuthenticated: false, expiresAt: null, csrfToken: null }
				);
			if (input === "/api/devices") {
				devicesCalls++;
				if (devicesCalls === 1) {
					authenticated = false;
					return response(null, 401);
				}
				return response({ devices: [device], pairings: [] });
			}
			if (String(input).startsWith("/api/library/skills")) return response({ skills: [] });
			if (String(input).includes("/deployment"))
				return response({
					targets: [],
					localSkills: [],
					desired: [],
					observed: [],
					lastReportedAt: null
				});
			return response({});
		});
		vi.stubGlobal("fetch", fetchMock);
		renderRoute("/devices");
		await screen.findByRole("dialog", { name: "Session expired" });
		expect(screen.getByRole("heading", { name: "Devices unavailable", hidden: true })).toBeInTheDocument();
		authenticated = true;
		csrfToken = "renewed-session-token";
		await act(async () => {
			broadcastMessage?.();
		});
		await screen.findByText("Office desktop");
		await waitFor(() => expect(screen.queryByRole("dialog", { name: "Session expired" })).not.toBeInTheDocument());
		expect(devicesCalls).toBeGreaterThan(1);
		expect(screen.queryByRole("heading", { name: "Devices unavailable" })).not.toBeInTheDocument();
	});
	it("stays signed in while a request from before the new session is still failing", async () => {
		let session: object = { ...sessionResponse, csrfToken: "first" };
		let expired = false;
		let holdDevices = false;
		let changed: (() => void) | null = null;
		vi.stubGlobal(
			"BroadcastChannel",
			class {
				set onmessage(handler: () => void) {
					changed = handler;
				}
				close() {}
				postMessage() {}
			}
		);
		let skillsLoaded = 0;
		const failed = new Set<string>();
		vi.stubGlobal(
			"fetch",
			vi.fn(async (input: string) => {
				if (input === "/api/setup/status") return response({ isConfigured: true });
				if (input === "/api/auth/session") return response(session);
				if (expired) {
					failed.add(input);
					return response(null, 401);
				}
				if (input === "/api/devices") {
					if (holdDevices) return new Promise(() => {});
					return response({ devices: [], pairings: [] });
				}
				if (String(input).startsWith("/api/library/skills")) {
					skillsLoaded++;
					return response({ skills: [] });
				}
				return response({});
			})
		);
		renderRoute("/");
		await screen.findByRole("heading", { name: "Library" });
		await waitFor(() => expect(skillsLoaded).toBeGreaterThan(0));
		const switchTo = (next: object) =>
			act(async () => {
				session = next;
				changed?.();
			});

		// Every request on the page fails, then the owner signs in and only some of them have recovered.
		expired = true;
		await switchTo({ ...sessionResponse, csrfToken: "second" });
		await waitFor(() => expect(failed.size).toBeGreaterThan(2));
		await switchTo({ isAuthenticated: false, expiresAt: null, csrfToken: null });
		await screen.findByRole("dialog", { name: "Session expired" });
		expired = false;
		holdDevices = true;
		const before = skillsLoaded;
		await switchTo({ ...sessionResponse, csrfToken: "third" });
		await waitFor(() => expect(skillsLoaded).toBeGreaterThan(before));
		await act(async () => new Promise(done => setTimeout(done, 50)));
		expect(screen.queryByRole("dialog", { name: "Session expired" })).not.toBeInTheDocument();
	});
});
