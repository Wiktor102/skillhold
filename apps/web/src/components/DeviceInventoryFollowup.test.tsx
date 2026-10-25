import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { MemoryRouter } from "react-router-dom";
import { afterEach, expect, it, vi } from "vitest";
import { DeviceStatus } from "./DeviceStatus";
import { DeviceDeployments } from "./DeviceDeployments";
import type { DeviceSummary } from "../api/devices";
const now = Date.parse("2026-10-25T12:00:00Z");
const device: DeviceSummary = {
	deviceId: "test",
	name: "Test",
	platform: "linux",
	agentVersion: "1",
	state: "online",
	negotiatedProtocol: 1,
	capabilities: [],
	createdAt: new Date(now).toISOString(),
	lastSeenAt: new Date(now).toISOString(),
	revokedAt: null
};
const inventory = {
	targets: [],
	desired: [],
	observed: [],
	lastReportedAt: new Date(now).toISOString(),
	localSkills: [
		{ skillId: "source", name: "Original", status: "available", sharedSkillId: "shared", relationship: "source" }
	]
};
afterEach(() => {
	cleanup();
	vi.unstubAllGlobals();
});
function mount(children: React.ReactNode) {
	return render(
		<QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
			<MemoryRouter>{children}</MemoryRouter>
		</QueryClientProvider>
	);
}
it("counts displayed rows, collapses both lists, and shares the inventory request", async () => {
	const fetch = vi.fn(async (url: string) =>
		Response.json(
			url.includes("library")
				? { skills: [{ skillId: "shared", name: "Shared", isShared: true, isDeleted: false }] }
				: inventory
		)
	);
	vi.stubGlobal("fetch", fetch);
	mount(
		<>
			<DeviceStatus device={device} observedAt={now} />
			<DeviceDeployments deviceId="test" revoked={false} csrfToken={null} />
		</>
	);
	const shared = await screen.findByText("Shared skills (1)");
	expect(shared.closest("details")).not.toHaveAttribute("open");
	const local = screen.getByText("On this computer (0)");
	expect(local.closest("details")).not.toHaveAttribute("open");
	fireEvent.click(local);
	expect(screen.getByText("No computer-specific or built-in skills to display.")).toBeVisible();
	expect(fetch.mock.calls.filter(([url]) => url.includes("deployment"))).toHaveLength(1);
});
it("opens on hover and focus, dismisses with Escape, toggles by touch and dismisses outside", async () => {
	vi.stubGlobal(
		"fetch",
		vi.fn(async () => Response.json(inventory))
	);
	mount(<DeviceStatus device={device} observedAt={now} />);
	const pill = screen.getByRole("button", { name: "Online" });
	fireEvent.mouseEnter(pill.parentElement!);
	expect(await screen.findByText(/Inventory reported/)).toBeVisible();
	fireEvent.keyDown(document, { key: "Escape" });
	expect(pill).toHaveAttribute("aria-expanded", "false");
	fireEvent.focus(pill);
	expect(pill).toHaveAttribute("aria-expanded", "true");
	fireEvent.pointerDown(pill);
	fireEvent.click(pill, { detail: 1 });
	expect(pill).toHaveAttribute("aria-expanded", "false");
	fireEvent.pointerDown(pill);
	fireEvent.click(pill, { detail: 1 });
	expect(pill).toHaveAttribute("aria-expanded", "true");
	fireEvent.pointerDown(document.body);
	expect(pill).toHaveAttribute("aria-expanded", "false");
});
it("keeps heartbeat connectivity when inventory fails and offers retry", async () => {
	const fetch = vi
		.fn()
		.mockResolvedValueOnce(new Response(null, { status: 503 }))
		.mockResolvedValue(Response.json(inventory));
	vi.stubGlobal("fetch", fetch);
	mount(<DeviceStatus device={device} observedAt={now} />);
	const pill = screen.getByRole("button", { name: "Online" });
	fireEvent.focus(pill);
	fireEvent.click(await screen.findByRole("button", { name: "Retry inventory" }));
	await waitFor(() => expect(screen.queryByRole("alert")).not.toBeInTheDocument());
	expect(pill).toHaveTextContent("Online");
});

it("keeps attention details in the popover and deduplicates shared/local reports", async () => {
	vi.stubGlobal(
		"fetch",
		vi.fn(async () =>
			Response.json({
				...inventory,
				observed: [{ skillId: "shared", status: "failed", errorCode: "delivery_failed" }],
				localSkills: [{ skillId: "local", sharedSkillId: "shared", status: "conflict" }]
			})
		)
	);
	mount(<DeviceStatus device={device} observedAt={now} />);
	await waitFor(() => expect(screen.queryByText(/Loading inventory/)).not.toBeInTheDocument());
	expect(screen.queryByText(/skill needs attention/)).not.toBeInTheDocument();
	fireEvent.focus(screen.getByRole("button", { name: "Online" }));
	expect(await screen.findByText("1 skill needs attention.")).toBeVisible();
	expect(screen.getByRole("link", { name: "Review skills in Library" })).toHaveAttribute("href", "/");
	expect(screen.queryByText(/No pending delivery/)).not.toBeInTheDocument();
});

it("labels successful local scans without claiming a live connection or delivery", async () => {
	vi.stubGlobal(
		"fetch",
		vi.fn(async (url: string) => Response.json(url.includes("library") ? { skills: [] } : inventory))
	);
	mount(<DeviceDeployments deviceId="test" revoked={false} csrfToken={null} />);
	fireEvent.click(await screen.findByText("On this computer (1)"));
	expect(screen.getByText(/Present in last inventory/)).toBeVisible();
	expect(screen.queryByText(/available|Ready|Online/)).not.toBeInTheDocument();
});
