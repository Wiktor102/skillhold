import { cleanup, fireEvent, render, screen, within } from "@testing-library/react";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { MemoryRouter } from "react-router-dom";
import { afterEach, beforeEach, expect, it, vi } from "vitest";
import type { DeviceSummary } from "../api/devices";
import { DevicesPage } from "./DevicesPage";

const observedAt = Date.parse("2026-10-04T12:00:00Z");
const recentHeartbeat = new Date(observedAt - 10_000).toISOString();
const staleHeartbeat = new Date(observedAt - 91_000).toISOString();

beforeEach(() => {
	vi.spyOn(Date, "now").mockReturnValue(observedAt);
});
afterEach(() => {
	cleanup();
	vi.restoreAllMocks();
	vi.unstubAllGlobals();
});

async function renderDevice(overrides: Partial<DeviceSummary>) {
	const device: DeviceSummary = {
		deviceId: "synthetic-device",
		name: "Synthetic computer",
		state: "online",
		revokedAt: null,
		platform: "linux-x64",
		agentVersion: "0.1.0",
		negotiatedProtocol: 1,
		capabilities: [],
		createdAt: new Date(observedAt - 86_400_000).toISOString(),
		lastSeenAt: recentHeartbeat,
		...overrides
	};
	vi.stubGlobal(
		"fetch",
		vi.fn(
			async url =>
				new Response(
					JSON.stringify(
						url === "/api/releases"
							? { releases: [], unavailableReason: null }
							: url === "/api/updates"
								? { jobs: [] }
								: String(url).includes("/deployment/")
									? {
											targets: [],
											localSkills: [],
											desired: [],
											observed: [],
											lastReportedAt: recentHeartbeat
										}
									: { devices: [device], pairings: [] }
					)
				)
		)
	);
	render(
		<QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
			<MemoryRouter initialEntries={["/devices"]}>
				<DevicesPage csrfToken="synthetic-csrf" />
			</MemoryRouter>
		</QueryClientProvider>
	);
	const heading = await screen.findByRole("heading", { name: "Synthetic computer" });
	return within(heading.closest("li")!);
}

it.each([
	["online", "Online"],
	["degraded", "Online · Degraded"],
	["error", "Online · Error"],
	["DEGRADED", "Online · Degraded"]
])("shows recent %s heartbeats with accurate reachability and health", async (state, label) => {
	const card = await renderDevice({ state });
	expect(card.getByText(label)).toBeInTheDocument();
	expect(card.queryByText("Offline")).not.toBeInTheDocument();
});

it.each(["online", "degraded", "error"])("shows stale %s heartbeats as offline", async state => {
	const card = await renderDevice({ state, lastSeenAt: staleHeartbeat });
	expect(card.getByText(/Last seen/)).toBeInTheDocument();
	expect(card.queryByText(/^Online/)).not.toBeInTheDocument();
});

it.each(["online", "degraded", "error"])("does not infer reachability for %s without a heartbeat", async state => {
	const card = await renderDevice({ state, lastSeenAt: null });
	expect(card.getByText("Offline")).toBeInTheDocument();
});

it("honors explicit offline state despite a recent heartbeat", async () => {
	const card = await renderDevice({ state: "offline" });
	expect(card.getByText(/Last seen/)).toBeInTheDocument();
	expect(card.queryByText(/^Online/)).not.toBeInTheDocument();
});

it.each([
	{ state: "degraded", revokedAt: recentHeartbeat },
	{ state: "error", revokedAt: recentHeartbeat },
	{ state: "revoked", revokedAt: null }
])("preserves revocation over recent heartbeat and state $state", async overrides => {
	const card = await renderDevice(overrides);
	expect(card.getAllByText("Revoked").length).toBeGreaterThan(0);
	expect(card.queryByText(/^Online/)).not.toBeInTheDocument();
	expect(card.queryByText("Offline")).not.toBeInTheDocument();
	fireEvent.click(card.getByRole("button", { name: /Actions for/ }));
	expect(card.queryByRole("button", { name: "Revoke" })).not.toBeInTheDocument();
	expect(card.queryByRole("link", { name: /View skills/ })).not.toBeInTheDocument();
});

it.each(["online", "offline"])("links the %s computer to its skills by device ID", async state => {
	const card = await renderDevice({ state });
	fireEvent.click(card.getByRole("button", { name: /Actions for/ }));
	expect(card.getByRole("link", { name: "View skills" })).toHaveAttribute(
		"href",
		"/?group=computer&device=synthetic-device"
	);
});

it("keeps enrollment and protocol in the same flat metadata group", async () => {
	const row = await renderDevice({});
	fireEvent.click(row.getByRole("button", { name: /Actions for/ }));
	fireEvent.click(screen.getByText("Technical details"));
	const card = within(screen.getByRole("dialog"));
	const enrolled = card.getByText("Enrolled");
	const protocol = card.getByText("Protocol");
	expect(enrolled.closest("dl")).toBe(protocol.closest("dl"));
	expect(card.getByText("Agent version").closest("dl")).toBe(protocol.closest("dl"));
	expect(card.getByText("Last seen").closest("dl")).toBe(protocol.closest("dl"));
	expect(card.queryByText("Created")).not.toBeInTheDocument();
	expect(card.queryByText("Connection details")).not.toBeInTheDocument();
});

it("keeps skill inventory out of device cards", async () => {
	const card = await renderDevice({});
	expect(card.queryByText(/Shared skills/)).not.toBeInTheDocument();
	expect(card.queryByText(/On this computer/)).not.toBeInTheDocument();
	expect(card.getByRole("button", { name: "Online" })).toBeInTheDocument();
});

it("explains how to reconnect an expired device", async () => {
	const row = await renderDevice({ platform: "win-x64", credentialExpiresAt: staleHeartbeat });
	fireEvent.click(row.getByText("Needs to reconnect"));
	expect(screen.getByRole("dialog")).toHaveTextContent("Skillhold.Agent.exe pair --recover");
	expect(screen.getByRole("dialog")).toHaveTextContent("Pending edits stay queued.");
});

it("waits for a new code, requires confirmation, and counts only shared skills", async () => {
	const client = new QueryClient({ defaultOptions: { queries: { retry: false, staleTime: Infinity } } });
	const old = { pairingId: "old", name: "Previous", displayCode: "11112222", platform: "linux-x64" };
	const current = { ...old, pairingId: "new", name: "Workstation", displayCode: "33334444" };
	client.setQueryData(["devices"], { devices: [], pairings: [old] });
	client.setQueryData(["library", false], { skills: [{ isShared: true }, { isShared: false }] });
	client.setQueryData(["bootstrap"], { isDevelopment: true });
	client.setQueryData(["releases"], { releases: [] });
	client.setQueryData(["updates"], { jobs: [] });
	const fetch = vi.fn(async (url: string, init?: RequestInit) =>
		init?.method === "POST"
			? new Response(null, { status: 204 })
			: Response.json(url === "/api/devices" ? { devices: [], pairings: [] } : {})
	);
	vi.stubGlobal("fetch", fetch);
	render(
		<QueryClientProvider client={client}>
			<MemoryRouter>
				<DevicesPage csrfToken="synthetic" />
			</MemoryRouter>
		</QueryClientProvider>
	);
	fireEvent.click(screen.getByText("Add device"));
	fireEvent.click(screen.getByText(/I’ve run it/));
	expect(screen.getByText(/Waiting for the device/)).toBeInTheDocument();
	expect(screen.getByText(/Review request from Previous/)).toBeInTheDocument();
	client.setQueryData(["devices"], { devices: [], pairings: [old, current] });
	await screen.findByText("33334444");
	expect(screen.queryByText("11112222")).toBeNull();
	expect(fetch.mock.calls.some(([, init]) => init?.method === "POST")).toBe(false);
	fireEvent.click(screen.getByText("Codes match"));
	expect(await screen.findByText("Workstation is connected")).toBeInTheDocument();
	expect(screen.getByText(/downloading your 1 shared skill now/)).toBeInTheDocument();
	expect(fetch.mock.calls.filter(([, init]) => init?.method === "POST").map(([url]) => url)).toEqual([
		"/api/pairings/new/approve"
	]);
	fireEvent.click(screen.getByText("Add another"));
	expect(screen.getByText("Linux")).toBeInTheDocument();
});
