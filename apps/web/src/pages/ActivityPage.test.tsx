import { act, cleanup, render, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { MemoryRouter, useLocation } from "react-router-dom";
import { afterEach, expect, it, vi } from "vitest";
import { ActivityPage } from "./ActivityPage";

const deviceMetadata = {
	state: "online",
	platform: "fixture-linux",
	agentVersion: "0.4.0-test",
	negotiatedProtocol: 1,
	capabilities: [],
	createdAt: "2026-10-04T12:00:00Z",
	lastSeenAt: null,
	revokedAt: null
};

afterEach(() => {
	cleanup();
	vi.unstubAllGlobals();
});

it("refreshes metadata-only local activity with owning-device links and revision details", async () => {
	let saved = false;
	const fetchMock = vi.fn(async (url: string) => {
		const data = url.startsWith("/api/activity/local")
			? {
					activities: saved
						? [
								{
									eventId: "local-event",
									operationId: "op",
									sourceDeviceId: "device",
									skillId: "local",
									revisionId: "local-revision",
									committedAt: "2026-10-04T12:00:00Z"
								}
							]
						: []
				}
			: url.startsWith("/api/library/changes")
				? { changes: [] }
				: url.startsWith("/api/library/skills")
					? { skills: [] }
					: url === "/api/devices"
						? {
								devices: [
									{
										...deviceMetadata,
										deviceId: "device",
										name: "Fixture laptop"
									}
								],
								pairings: []
							}
						: {
								targets: [],
								desired: [],
								observed: [],
								localSkills: [{ skillId: "local", name: "Local notes" }]
							};
		return new Response(JSON.stringify(data));
	});
	vi.stubGlobal("fetch", fetchMock);
	const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
	render(
		<QueryClientProvider client={client}>
			<MemoryRouter>
				<ActivityPage csrfToken="csrf" />
			</MemoryRouter>
		</QueryClientProvider>
	);
	expect(await screen.findByText(/No changes yet/)).toBeInTheDocument();
	expect(screen.getByRole("tab", { name: "History" })).toHaveAttribute("aria-selected", "true");
	saved = true;
	await userEvent.click(screen.getByRole("button", { name: "Refresh" }));
	const link = await screen.findByRole("link", { name: "Local notes" });
	expect(link).toHaveAttribute("href", "/devices/device/local/local");
	expect(screen.getByText("Local edit")).toBeInTheDocument();
	expect(screen.getByText("local-revision")).toBeInTheDocument();
	await waitFor(() =>
		expect(fetchMock.mock.calls.filter(([url]) => url.startsWith("/api/activity/local"))).toHaveLength(2)
	);
	act(() =>
		client.setQueryData(["deployment", "device"], {
			targets: [],
			desired: [],
			observed: [],
			localSkills: [{ skillId: "local", name: "Renamed locally" }]
		})
	);
	expect(await screen.findByRole("link", { name: "Renamed locally" })).toBeInTheDocument();
	act(() => client.setQueryData(["devices"], { devices: [], pairings: [] }));
	await userEvent.click(screen.getByRole("tab", { name: "Delivery" }));
	expect(await screen.findByText("No enrolled devices.")).toBeInTheDocument();
	expect(client.getQueryData(["activity"])).toBeUndefined();
	expect(fetchMock.mock.calls.some(([url]) => url.includes("local-commands"))).toBe(false);
});

it("opens Delivery from its URL and puts actionable reports ahead of normal pending delivery", async () => {
	const skill = { skillId: "shared", name: "Release checklist", revisionId: "shared-revision" };
	const devices = [
		{ ...deviceMetadata, deviceId: "waiting", name: "Waiting computer" },
		{ ...deviceMetadata, deviceId: "collision", name: "Computer with conflict" }
	];
	const desired = [{ skillId: "shared", targetId: "agents", enabled: true }];
	vi.stubGlobal(
		"fetch",
		vi.fn(async (url: string) => {
			const delivery = (status: string, errorCode: string) => ({
				targets: [],
				desired: status === "pending" ? [{ ...desired[0], action: "keep-local" }] : desired,
				observed: [
					{ skillId: "shared", targetId: "agents", status, errorCode, needsAttention: status !== "pending" }
				],
				localSkills: []
			});
			const data = url.startsWith("/api/library/skills")
				? { skills: [skill] }
				: url.startsWith("/api/library/changes")
					? { changes: [] }
					: url.startsWith("/api/activity/local")
						? { activities: [] }
						: url === "/api/devices"
							? { devices, pairings: [] }
							: url.includes("/collision/")
								? delivery("conflict", "versions_differ")
								: delivery("pending", "revision_pending");
			return new Response(JSON.stringify(data));
		})
	);
	function CurrentUrl() {
		const { pathname, search } = useLocation();
		return <output aria-label="Current URL">{pathname + search}</output>;
	}
	const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
	render(
		<QueryClientProvider client={client}>
			<MemoryRouter initialEntries={["/activity?view=delivery"]}>
				<ActivityPage csrfToken="csrf" />
				<CurrentUrl />
			</MemoryRouter>
		</QueryClientProvider>
	);

	const panel = screen.getByRole("tabpanel", { name: "Delivery" });
	await within(panel).findByText("Pending");
	const [affected, waiting] = within(panel).getAllByRole("region");
	expect(affected).toHaveAccessibleName("Computer with conflict");
	expect(waiting).toHaveAccessibleName("Waiting computer");
	expect(within(affected).getByText("Conflict")).toBeVisible();
	const recovery = within(affected).getByRole("link", { name: /Resolve conflict/ });
	expect(recovery).toHaveAttribute("href", "/skills/shared#computer-collision");
	expect(within(waiting).queryByRole("link")).toBeNull();
	expect(within(waiting).getByText("Keep local")).toBeVisible();
	await userEvent.click(within(waiting).getByText("Details"));
	expect(within(waiting).getByText("Computer-specific version")).toBeVisible();
	expect(within(waiting).queryByText("shared-revision")).toBeNull();
	expect(within(affected).getByText("versions_differ")).not.toBeVisible();
	await userEvent.click(within(affected).getByText("Details"));
	expect(within(affected).getByText("versions_differ")).toBeVisible();
	expect(within(affected).getByText("shared-revision")).toBeVisible();

	const deliveryTab = screen.getByRole("tab", { name: "Delivery" });
	act(() => deliveryTab.focus());
	await userEvent.keyboard("{ArrowLeft}");
	expect(screen.getByRole("tab", { name: "History" })).toHaveFocus();
	expect(screen.getByRole("tabpanel", { name: "History" })).toBeVisible();
	expect(screen.getByLabelText("Current URL")).toHaveTextContent(/^\/activity$/);
	await userEvent.keyboard("{End}");
	expect(deliveryTab).toHaveFocus();
	expect(panel).toBeVisible();
	expect(screen.getByLabelText("Current URL")).toHaveTextContent("/activity?view=delivery");
});
