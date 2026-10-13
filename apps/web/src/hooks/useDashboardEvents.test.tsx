import { QueryClient, QueryClientProvider, useQuery } from "@tanstack/react-query";
import { act, cleanup, render, screen, waitFor } from "@testing-library/react";
import { afterEach, expect, it, vi } from "vitest";
import { bootstrapQuery } from "../api/queries";
import { useDashboardEvents } from "./useDashboardEvents";

const transport = vi.hoisted(() => ({
	handlers: new Map<string, () => void>(),
	reconnected: undefined as (() => void) | undefined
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
				start: async () => {},
				stop: async () => {},
				on: (name: string, callback: () => void) => transport.handlers.set(name, callback),
				onreconnecting: () => {},
				onreconnected: (callback: () => void) => {
					transport.reconnected = callback;
				}
			};
		}
	}
}));
afterEach(() => {
	cleanup();
	transport.handlers.clear();
	transport.reconnected = undefined;
	vi.unstubAllGlobals();
});
const keys = {
	library: ["library", false],
	detail: ["library", "skill"],
	history: ["library", "skill", "history"],
	snapshot: ["library", "skill", "snapshot", "revision"],
	hashes: ["snapshot-hashes", "revision"],
	deployment: ["deployment", "device"],
	devices: ["devices"],
	activity: ["activity"],
	auth: ["auth-session"],
	bootstrap: ["bootstrap"]
};
function Probe() {
	return <p>{useDashboardEvents()}</p>;
}
async function fixture() {
	const client = new QueryClient();
	render(
		<QueryClientProvider client={client}>
			<Probe />
		</QueryClientProvider>
	);
	await screen.findByText("connected");
	await waitFor(() => expect(transport.handlers.size).toBe(3));
	Object.values(keys).forEach(key => client.setQueryData(key, {}));
	return client;
}
const invalidated = (client: QueryClient, key: keyof typeof keys) => client.getQueryState(keys[key])?.isInvalidated;

it("events refresh mutable resources without refetching pinned revisions or authentication", async () => {
	const client = await fixture();
	act(() => transport.handlers.get("DeploymentChanged")?.());
	await waitFor(() => expect(invalidated(client, "deployment")).toBe(true));
	expect(invalidated(client, "activity")).toBe(true);
	for (const key of ["snapshot", "hashes", "auth"] as const) expect(invalidated(client, key)).toBe(false);
	client.clear();
});

it("batched library and authority events retain immutable snapshots while refreshing both live resources", async () => {
	const client = await fixture();
	act(() => {
		transport.handlers.get("LibraryChanged")?.();
		transport.handlers.get("AuthorityChanged")?.();
	});
	await waitFor(() => expect(invalidated(client, "devices")).toBe(true));
	for (const key of ["library", "detail", "history", "activity", "deployment"] as const)
		expect(invalidated(client, key)).toBe(true);
	for (const key of ["snapshot", "hashes", "auth"] as const) expect(invalidated(client, key)).toBe(false);
	act(() => transport.reconnected?.());
	expect(invalidated(client, "auth")).toBe(true);
	expect(invalidated(client, "bootstrap")).toBe(true);
	expect(invalidated(client, "snapshot")).toBe(false);
	client.clear();
});

it("library changes refresh desired deployment revisions without invalidating pinned snapshots", async () => {
	const client = await fixture();
	act(() => transport.handlers.get("LibraryChanged")?.());
	await waitFor(() => expect(invalidated(client, "deployment")).toBe(true));
	for (const key of ["library", "activity"] as const) expect(invalidated(client, key)).toBe(true);
	for (const key of ["snapshot", "hashes", "auth"] as const) expect(invalidated(client, key)).toBe(false);
	client.clear();
});

it("recovery refreshes server version and development identity after a restart", async () => {
	let restarted = false;
	vi.stubGlobal(
		"fetch",
		vi.fn(async () =>
			Response.json({
				serverVersion: restarted ? "0.8.0" : "0.7.0",
				protocol: { minimum: 1, maximum: 1, preferred: 1 },
				capabilities: [],
				isDevelopment: !restarted
			})
		)
	);
	function ServerIdentity() {
		useDashboardEvents();
		const bootstrap = useQuery(bootstrapQuery);
		return (
			<p>
				{bootstrap.data?.serverVersion} {bootstrap.data?.isDevelopment ? "DEV" : "production"}
			</p>
		);
	}
	const client = new QueryClient();
	render(
		<QueryClientProvider client={client}>
			<ServerIdentity />
		</QueryClientProvider>
	);
	await screen.findByText("0.7.0 DEV");
	await waitFor(() => expect(transport.reconnected).toBeDefined());
	restarted = true;
	act(() => transport.reconnected?.());
	await screen.findByText("0.8.0 production");
	client.clear();
	vi.unstubAllGlobals();
});
