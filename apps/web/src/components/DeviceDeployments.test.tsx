import { cleanup, render, screen } from "@testing-library/react";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { MemoryRouter } from "react-router-dom";
import { afterEach, expect, it, vi } from "vitest";
import { DeviceDeployments } from "./DeviceDeployments";
afterEach(() => {
	cleanup();
	vi.unstubAllGlobals();
});

it("shows inventory and attention without per-agent selection controls or revision identifiers", async () => {
	const fetch = vi.fn(async (url: string) =>
		Response.json(
			url.includes("library")
				? { skills: [{ skillId: "shared", name: "notes", isDeleted: false, revisionId: "private-revision" }] }
				: {
						targets: [{ targetId: "codex", availability: "available", constraint: "Selections must agree" }],
						desired: [],
						observed: [
							{
								skillId: "shared",
								targetId: "agents",
								status: "conflict",
								errorCode: "local_change",
								appliedRevisionId: "private-revision"
							}
						],
						localSkills: [
							{
								skillId: "local",
								name: "notes",
								kind: "personal",
								status: "available",
								sharedSkillId: "shared",
								relationship: "exception"
							}
						],
						lastReportedAt: new Date().toISOString()
					}
		)
	);
	vi.stubGlobal("fetch", fetch);
	render(
		<QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
			<MemoryRouter>
				<DeviceDeployments deviceId="computer" csrfToken="csrf" revoked={false} />
			</MemoryRouter>
		</QueryClientProvider>
	);
	expect(await screen.findByText("Using a computer-specific version")).toBeInTheDocument();
	expect(screen.getByText("Needs attention")).toBeInTheDocument();
	expect(screen.getByText(/1 skill needs attention/)).toBeInTheDocument();
	expect(screen.getByText("local_change")).not.toBeVisible();
	expect(screen.queryByRole("checkbox")).not.toBeInTheDocument();
	expect(screen.queryByText(/private-revision|Selections must agree/)).not.toBeInTheDocument();
	expect(screen.getByRole("link", { name: "View computer-specific skill" })).toHaveAttribute(
		"href",
		"/devices/computer/local/local"
	);
});

it("reports Ready after a healthy inventory without an installation checklist", async () => {
	vi.stubGlobal(
		"fetch",
		vi.fn(async (url: string) =>
			Response.json(
				url.includes("library")
					? { skills: [] }
					: { targets: [], desired: [], observed: [], localSkills: [], lastReportedAt: new Date().toISOString() }
			)
		)
	);
	render(
		<QueryClientProvider client={new QueryClient()}>
			<MemoryRouter>
				<DeviceDeployments deviceId="computer" csrfToken="csrf" revoked={false} />
			</MemoryRouter>
		</QueryClientProvider>
	);
	expect(await screen.findByText("Ready")).toBeInTheDocument();
	expect(screen.queryByRole("checkbox")).not.toBeInTheDocument();
});

it.each([false, true])(
	"links stopped or deleted skills needing attention and hides resolved records: %s",
	async isDeleted => {
		vi.stubGlobal(
			"fetch",
			vi.fn(async (url: string) =>
				Response.json(
					url.includes("library")
						? {
								skills: [
									{ skillId: "stopped", name: "notes", isDeleted, isShared: false },
									{ skillId: "retained", name: "ready-copy", isDeleted: false, isShared: false }
								]
							}
						: {
								targets: [],
								desired: [],
								localSkills: [],
								lastReportedAt: new Date().toISOString(),
								observed: [
									{
										skillId: "stopped",
										targetId: "agents",
										status: "conflict",
										errorCode: "versions_differ"
									},
									{ skillId: "retained", targetId: "agents", status: "retained" }
								]
							}
				)
			)
		);
		render(
			<QueryClientProvider client={new QueryClient()}>
				<MemoryRouter>
					<DeviceDeployments deviceId="computer" csrfToken="csrf" revoked={false} />
				</MemoryRouter>
			</QueryClientProvider>
		);
		expect(
			await screen.findByRole("link", { name: isDeleted ? "notes · Deleted" : "notes · Sharing stopped" })
		).toHaveAttribute("href", "/skills/stopped");
		expect(screen.getByText(/1 skill needs attention/)).toBeInTheDocument();
		expect(screen.queryByText(/ready-copy/)).not.toBeInTheDocument();
		expect(screen.queryByRole("checkbox")).not.toBeInTheDocument();
	}
);

it.each([false, true])(
	"keeps the original accessible with stale inventory after sharing stops or is deleted: %s",
	async isDeleted => {
		vi.stubGlobal(
			"fetch",
			vi.fn(async (url: string) =>
				Response.json(
					url.includes("library")
						? { skills: [{ skillId: "shared", name: "shared-name", isShared: false, isDeleted }] }
						: {
								targets: [],
								desired: [],
								observed: [],
								lastReportedAt: null,
								localSkills: [
									{
										skillId: "original",
										name: "cursor-original",
										kind: "personal",
										status: "available",
										sharedSkillId: "shared",
										relationship: "source"
									}
								]
							}
				)
			)
		);
		render(
			<QueryClientProvider client={new QueryClient()}>
				<MemoryRouter>
					<DeviceDeployments deviceId="computer" csrfToken="csrf" revoked={false} />
				</MemoryRouter>
			</QueryClientProvider>
		);
		expect(await screen.findByRole("link", { name: "cursor-original" })).toHaveAttribute(
			"href",
			"/devices/computer/local/original"
		);
	}
);
