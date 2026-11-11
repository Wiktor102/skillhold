import { cleanup, fireEvent, render, screen } from "@testing-library/react";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { MemoryRouter } from "react-router-dom";
import { afterEach, expect, it, vi } from "vitest";
import { DeviceStatus } from "./DeviceStatus";
import { DeviceDeployments } from "./DeviceDeployments";
import type { DeviceSummary } from "../api/devices";

afterEach(() => {
	cleanup();
	vi.unstubAllGlobals();
});
it.each([
	["pending", "revision_pending", false],
	["pending", "publishing_local_version", false],
	["pending", "unknown_error", true],
	["failed", "revision_pending", true],
	["conflict", "publishing_local_version", true],
	["conflict", null, true]
])("reports %s / %s consistently in computer status and inventory", async (status, errorCode, attention) => {
	const now = Date.parse("2026-10-25T12:00:00Z");
	vi.stubGlobal(
		"fetch",
		vi.fn(async (url: string) =>
			Response.json(
				url.includes("library")
					? {
							skills: [
								{ skillId: "shared", name: "Shared", isShared: true },
								{ skillId: "stopped", name: "Stopped", isShared: false }
							]
						}
					: {
							targets: [],
							desired: [],
							localSkills: [],
							lastReportedAt: new Date(now).toISOString(),
							observed: ["shared", "stopped"].map(skillId => ({
								skillId,
								targetId: "agents",
								status,
								errorCode
							}))
						}
			)
		)
	);
	render(
		<QueryClientProvider client={new QueryClient()}>
			<MemoryRouter>
				<DeviceStatus
					device={
						{
							deviceId: "computer",
							state: "online",
							lastSeenAt: new Date(now).toISOString(),
							revokedAt: null
						} as DeviceSummary
					}
					observedAt={now}
				/>
				<DeviceDeployments deviceId="computer" csrfToken={null} revoked={false} />
			</MemoryRouter>
		</QueryClientProvider>
	);
	fireEvent.click(await screen.findByText(`Shared skills (${attention ? 2 : 1})`));
	expect(screen.queryAllByText("Needs attention")).toHaveLength(attention ? 2 : 0);
	if (errorCode) {
		const code = screen.getAllByText(errorCode)[0];
		expect(code).not.toBeVisible();
		fireEvent.click(screen.getAllByText("Delivery details")[0]);
		expect(code).toBeVisible();
	}
	fireEvent.focus(screen.getByRole("button", { name: "Online" }));
	expect(await screen.findByText(attention ? "2 skills need attention." : "2 pending delivery reports.")).toBeVisible();
});
