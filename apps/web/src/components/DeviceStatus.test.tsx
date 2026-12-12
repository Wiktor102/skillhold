import { cleanup, fireEvent, render, screen } from "@testing-library/react";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { MemoryRouter } from "react-router-dom";
import { afterEach, expect, it, vi } from "vitest";
import { DeviceStatus } from "./DeviceStatus";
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
])("reports %s / %s in the computer status", async (status, errorCode, attention) => {
	const now = Date.parse("2026-10-25T12:00:00Z");
	vi.stubGlobal(
		"fetch",
		vi.fn(async () =>
			Response.json({
				targets: [],
				desired: [],
				localSkills: [],
				lastReportedAt: new Date(now).toISOString(),
				observed: ["shared", "stopped"].map(skillId => ({
					skillId,
					targetId: "agents",
					status,
					errorCode,
					needsAttention: attention
				}))
			})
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
			</MemoryRouter>
		</QueryClientProvider>
	);
	fireEvent.focus(screen.getByRole("button", { name: "Online" }));
	expect(await screen.findByText(attention ? "2 skills need attention." : "2 pending delivery reports.")).toBeVisible();
});
