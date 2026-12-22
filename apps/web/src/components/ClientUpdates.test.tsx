import { cleanup, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { afterEach, expect, it, vi } from "vitest";
import type { DeviceSummary } from "../api/devices";
import { ClientUpdates } from "./ClientUpdates";
import { updateEligibility } from "../api/updateEligibility";
const device: DeviceSummary = {
	deviceId: "00000000-0000-0000-0000-000000000001",
	name: "Synthetic Linux",
	platform: "linux-x64",
	agentVersion: "0.6.0",
	state: "offline",
	capabilities: ["remote-updates-v1"],
	negotiatedProtocol: 1,
	createdAt: "2026-10-01T00:00:00Z",
	lastSeenAt: null,
	revokedAt: null
};
const release = {
	releaseId: "synthetic-release",
	version: "0.7.0",
	trustKeyId: "fixture-key",
	protocolMinimum: 1,
	protocolMaximum: 1,
	artifacts: [
		{
			component: "client",
			platform: "linux",
			architecture: "x64",
			fileName: "agent.zip",
			sha256: "synthetic-hash",
			sizeBytes: 1
		}
	]
};
const job = {
	jobId: "synthetic-job",
	operationId: "synthetic-operation",
	deviceId: device.deviceId,
	releaseId: release.releaseId,
	version: release.version,
	state: "queued",
	checkpoint: 0,
	errorCode: null,
	observedVersion: null,
	localHealthy: false,
	createdAt: "2026-10-07T00:00:00Z",
	updatedAt: "2026-10-07T00:00:00Z"
};
afterEach(() => {
	cleanup();
	vi.unstubAllGlobals();
});
function mount(
	devices = [device],
	handler?: (url: string, init?: RequestInit) => Response | Promise<Response>,
	onSessionExpired = vi.fn()
) {
	const fetch = vi.fn(async (url: string, init?: RequestInit) => {
		if (handler && (init?.method === "POST" || url === "/api/updates")) return handler(url, init);
		return new Response(
			JSON.stringify(url === "/api/releases" ? { releases: [release], unavailableReason: null } : { jobs: [] })
		);
	});
	vi.stubGlobal("fetch", fetch);
	render(
		<QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
			<ClientUpdates
				devices={devices}
				csrfToken="synthetic-csrf"
				onSessionExpired={onSessionExpired}
				onInstall={vi.fn()}
			>
				{version => devices.map(d => <div key={d.deviceId}>{version(d)}</div>)}
			</ClientUpdates>
		</QueryClientProvider>
	);
	return fetch;
}
async function select() {
	fireEvent.click(await screen.findByText("Choose version…"));
	expect(screen.getByRole("checkbox", { name: /Synthetic Linux/ })).toBeChecked();
	expect(screen.queryByText(/fixture-key|Protocol incompatible/)).toBeNull();
}
it("filters incompatible devices and keeps offline devices eligible", async () => {
	mount([
		device,
		{ ...device, deviceId: "other", name: "Old client", capabilities: [] },
		{ ...device, deviceId: "wrong", name: "Wrong protocol", negotiatedProtocol: 2 },
		{ ...device, deviceId: "same", name: "Already current", agentVersion: "0.7.0" }
	]);
	await select();
	expect(screen.getByRole("checkbox", { name: /Old client/ })).toBeDisabled();
	expect(screen.getByRole("checkbox", { name: /Wrong protocol/ })).toBeDisabled();
	expect(screen.getByRole("checkbox", { name: /Already current/ })).toBeDisabled();
	expect(within(screen.getByRole("dialog")).getByRole("button", { name: "Update 1 device" })).toBeEnabled();
});
it("queues an offline device once on repeated clicks with CSRF", async () => {
	let resolve!: (value: Response) => void;
	const fetch = mount([device], (_url, init) =>
		init?.method === "POST"
			? new Promise<Response>(done => {
					resolve = done;
				})
			: new Response(JSON.stringify({ jobs: [] }))
	);
	await select();
	const button = within(screen.getByRole("dialog")).getByRole("button", { name: "Update 1 device" });
	fireEvent.click(button);
	fireEvent.click(button);
	await waitFor(() => expect(fetch.mock.calls.filter(call => call[1]?.method === "POST")).toHaveLength(1));
	const request = fetch.mock.calls.find(call => call[1]?.method === "POST")!;
	expect(request[1]?.headers).toMatchObject({ "X-CSRF-Token": "synthetic-csrf" });
	expect(JSON.parse(request[1]?.body as string)).toMatchObject({
		releaseId: release.releaseId,
		deviceIds: [device.deviceId]
	});
	resolve(new Response(JSON.stringify({ jobs: [job] })));
	expect(await screen.findByText("Queued · Cancel")).toBeInTheDocument();
	expect(screen.queryByRole("dialog")).toBeNull();
});
it("retries an uncertain response with the original operation id", async () => {
	let posts = 0;
	const fetch = mount([device], (_url, init) => {
		if (init?.method !== "POST") return new Response(JSON.stringify({ jobs: [] }));
		if (++posts === 1) throw new TypeError("Synthetic disconnected response");
		return new Response(JSON.stringify({ jobs: [job] }));
	});
	await select();
	fireEvent.click(within(screen.getByRole("dialog")).getByRole("button", { name: "Update 1 device" }));
	await screen.findByRole("alert");
	fireEvent.click(within(screen.getByRole("dialog")).getByRole("button", { name: "Update 1 device" }));
	await screen.findByText("Queued · Cancel");
	const bodies = fetch.mock.calls
		.filter(call => call[1]?.method === "POST")
		.map(call => JSON.parse(call[1]?.body as string));
	expect(bodies[0]).toEqual(bodies[1]);
});
it("cancels queued jobs and refreshes durable state", async () => {
	let cancelled = false;
	const fetch = mount([device], (_url, init) => {
		if (init?.method === "POST") {
			cancelled = true;
			return new Response(JSON.stringify({ ...job, state: "cancelled" }));
		}
		return new Response(JSON.stringify({ jobs: [{ ...job, state: cancelled ? "cancelled" : "queued" }] }));
	});
	fireEvent.click(await screen.findByRole("button", { name: "Queued · Cancel" }));
	await screen.findByText("Update to 0.7.0");
	expect(fetch.mock.calls.some(call => call[0] === "/api/updates/synthetic-job/cancel")).toBe(true);
	expect(screen.queryByRole("button", { name: "Queued · Cancel" })).not.toBeInTheDocument();
});
it("propagates expired sessions and says the update check failed", async () => {
	const expired = vi.fn();
	mount([device], () => new Response("{}", { status: 401 }), expired);
	expect(await screen.findByRole("alert")).toHaveTextContent("Could not check for device updates");
	await waitFor(() => expect(expired).toHaveBeenCalled());
});
it("shows reported version, rollback and local health separately", async () => {
	mount(
		[device],
		() =>
			new Response(
				JSON.stringify({
					jobs: [
						{
							...job,
							state: "rolled-back",
							observedVersion: "0.6.0",
							localHealthy: true,
							errorCode: "health-timeout"
						}
					]
				})
			)
	);
	fireEvent.click(await screen.findByText("Update failed · Details"));
	expect(await screen.findByText("Rolled back · restored 0.6.0")).toBeInTheDocument();
	expect(screen.queryByText(/Waiting for server acknowledgement/)).not.toBeInTheDocument();
	expect(screen.getByText(/health-timeout/)).toBeInTheDocument();
});

it("matches Windows runtime identifiers and semantic version precedence", () => {
	const windows = { ...device, platform: "win-x64", agentVersion: "0.7.0-rc.2" };
	const windowsRelease = {
		...release,
		artifacts: [{ ...release.artifacts[0], platform: "windows" }]
	};
	expect(updateEligibility(windows, windowsRelease, [])).toBeNull();
	expect(updateEligibility(windows, { ...windowsRelease, version: "0.7.0-rc.10" }, [])).toBeNull();
	expect(updateEligibility(windows, { ...windowsRelease, version: "0.7.0-rc.1" }, [])).toMatch(/newer/);
	expect(
		updateEligibility({ ...windows, agentVersion: "0.7.0" }, { ...windowsRelease, version: "0.7.0-rc.10" }, [])
	).toMatch(/newer/);
});

it("explains native Windows manual repair without promising automatic rollback", async () => {
	mount(
		[device],
		() => new Response(JSON.stringify({ jobs: [{ ...job, state: "failed", errorCode: "msix-repair-required" }] }))
	);
	fireEvent.click(await screen.findByText("Update failed · Details"));
	expect(await screen.findByText(/Windows package repair is required/)).toHaveTextContent(
		"Automatic rollback is not guaranteed"
	);
});
it("queues only the chosen row", async () => {
	const fetch = mount([device, { ...device, deviceId: "other" }], (_, init) =>
		Response.json({ jobs: init?.method === "POST" ? [job] : [] })
	);
	fireEvent.click((await screen.findAllByText("Update to 0.7.0"))[0]);
	await screen.findByText("Queued · Cancel");
	expect(JSON.parse(String(fetch.mock.calls.find(c => c[1]?.method === "POST")?.[1]?.body)).deviceIds).toEqual([
		device.deviceId
	]);
});
it("shows progress without offering another update", async () => {
	mount([device], () => Response.json({ jobs: [{ ...job, state: "installing", localHealthy: true }] }));
	expect(await screen.findByRole("progressbar")).toHaveAccessibleName("Waiting for server acknowledgement");
	expect(screen.queryByText("Choose version…")).toBeNull();
});

it("queues every eligible device within the API limit and excludes current devices", async () => {
	const devices = Array.from({ length: 101 }, (_, index) => ({ ...device, deviceId: "device-" + index }));
	const fetch = mount([...devices, { ...device, agentVersion: release.version }], () => Response.json({ jobs: [] }));
	fireEvent.click(await screen.findByText("Update 101 devices"));
	await waitFor(() => expect(fetch.mock.calls.filter(([, init]) => init?.method === "POST")).toHaveLength(2));
	const bodies = fetch.mock.calls
		.filter(([, init]) => init?.method === "POST")
		.map(([, init]) => JSON.parse(String(init?.body)));
	expect(bodies.map(body => body.deviceIds.length)).toEqual([100, 1]);
	expect(bodies.flatMap(body => body.deviceIds)).toEqual(devices.map(d => d.deviceId).sort());
	expect(bodies[0].operationId).not.toEqual(bodies[1].operationId);
});

it.each([
	["not configured", { releases: [], unavailableReason: "Configure it.", isConfigured: false }, 200, null],
	["broken", { releases: [], unavailableReason: "Invalid.", isConfigured: true }, 200, /can’t be updated right now/],
	["failed", {}, 500, /Could not check for device updates/]
])("shows only the version when updates are %s, and a problem only if there is one", async (_, body, status, problem) => {
	const fetch = vi.fn(async (url: string) =>
		url === "/api/releases" ? Response.json(body, { status }) : Response.json({ jobs: [] })
	);
	vi.stubGlobal("fetch", fetch);
	const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
	const old = { ...device, capabilities: [] };
	render(
		<QueryClientProvider client={client}>
			<ClientUpdates devices={[old]} csrfToken="synthetic-csrf" onInstall={vi.fn()}>
				{version => version(old)}
			</ClientUpdates>
		</QueryClientProvider>
	);
	await waitFor(() => expect(client.getQueryState(["releases"])?.fetchStatus).toBe("idle"));
	if (problem) expect(await screen.findByText(problem)).toBeInTheDocument();
	else expect(screen.queryByText(/updated right now|Configure it/)).toBeNull();
	expect(screen.getByText("0.6.0")).toBeInTheDocument();
	expect(screen.queryByText("Reinstall to enable updates")).toBeNull();
});
