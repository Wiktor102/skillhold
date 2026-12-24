import { QueryClient, QueryClientProvider, useQuery, onlineManager } from "@tanstack/react-query";
import { act, cleanup, fireEvent, render, screen } from "@testing-library/react";
import { afterEach, expect, it, vi } from "vitest";
import { fetchSession } from "../api/auth";
import { requestJson, requestVoid } from "../api/request";
import { useServerConnection } from "./useServerConnection";
import { ServerConnectionProvider } from "../components/ServerConnectionProvider";

const session = { isAuthenticated: true, expiresAt: "2099-01-01T00:00:00Z", csrfToken: "synthetic-csrf" };
afterEach(() => {
	cleanup();
	onlineManager.setOnline(true);
	vi.useRealTimers();
	vi.unstubAllGlobals();
	vi.restoreAllMocks();
});

function Probe() {
	useQuery({
		queryKey: ["auth-session"],
		queryFn: ({ signal }) => fetchSession(signal),
		initialData: session,
		staleTime: Infinity
	});
	const { isUnavailable, isRetrying, isRestored, retry } = useServerConnection();
	return (
		<>
			<p>{isUnavailable ? "Unavailable" : isRestored ? "Restored" : "Available"}</p>
			<button disabled={isRetrying} onClick={retry}>
				Retry
			</button>
		</>
	);
}

it("automatically probes once at a time and stops its timers on recovery and unmount", async () => {
	vi.useFakeTimers();
	let complete!: (response: Response) => void;
	const fetch = vi.fn().mockRejectedValueOnce(new TypeError("Synthetic outage"));
	fetch.mockImplementationOnce(
		() =>
			new Promise<Response>(resolve => {
				complete = resolve;
			})
	);
	vi.stubGlobal("fetch", fetch);
	const client = new QueryClient({ defaultOptions: { queries: { retry: false, gcTime: Infinity } } });
	const view = render(
		<QueryClientProvider client={client}>
			<ServerConnectionProvider>
				<Probe />
			</ServerConnectionProvider>
		</QueryClientProvider>
	);
	await act(async () => {
		await requestVoid("/api/synthetic", "loading data", {}).catch(() => {});
	});
	expect(screen.getByText("Unavailable")).toBeInTheDocument();
	await act(async () => {
		await vi.advanceTimersByTimeAsync(15_000);
	});
	expect(fetch).toHaveBeenCalledTimes(2);
	expect(screen.getByRole("button", { name: "Retry" })).toBeDisabled();
	await act(async () => {
		complete(Response.json(session));
	});
	expect(screen.getByText("Restored")).toBeInTheDocument();
	await act(async () => {
		await vi.advanceTimersByTimeAsync(15_000);
	});
	expect(fetch).toHaveBeenCalledTimes(2);
	expect(screen.getByText("Available")).toBeInTheDocument();
	await act(async () => {
		window.dispatchEvent(new Event("offline"));
	});
	view.unmount();
	await vi.advanceTimersByTimeAsync(15_000);
	expect(fetch).toHaveBeenCalledTimes(2);
	client.clear();
});

it("refreshes mutable data and failed first snapshots while retaining successful revision snapshots", async () => {
	let offline = true;
	const fetch = vi.fn(async (url: string) => {
		if (offline) throw new TypeError("Synthetic outage");
		return Response.json(url === "/api/auth/session" ? session : { value: "new" });
	});
	vi.stubGlobal("fetch", fetch);
	const client = new QueryClient({ defaultOptions: { queries: { retry: false, staleTime: Infinity, gcTime: Infinity } } });
	const pinned = vi.fn(async () => ({ value: "pinned" }));
	const mutable = vi.fn(async () => ({ value: "refreshed" }));
	function Data() {
		useQuery({
			queryKey: ["library", "saved", "snapshot", "revision"],
			queryFn: pinned,
			initialData: { value: "pinned" }
		});
		useQuery({ queryKey: ["devices"], queryFn: mutable, initialData: { value: "old" } });
		const first = useQuery({
			queryKey: ["library", "first", "snapshot", "revision"],
			queryFn: () => requestJson("/api/first", "loading snapshot", {}, data => data as { value: string })
		});
		return <p>{first.data?.value ?? "No snapshot"}</p>;
	}
	render(
		<QueryClientProvider client={client}>
			<ServerConnectionProvider>
				<Probe />
				<Data />
			</ServerConnectionProvider>
		</QueryClientProvider>
	);
	await screen.findByText("Unavailable");
	offline = false;
	await act(async () => {
		await requestVoid("/api/non-session", "checking other data", {});
	});
	expect(screen.getByText("Unavailable")).toBeInTheDocument();
	expect(mutable).not.toHaveBeenCalled();
	await act(async () => {
		fireEvent.click(screen.getByRole("button", { name: "Retry" }));
	});
	await screen.findByText("new");
	expect(pinned).not.toHaveBeenCalled();
	expect(mutable).toHaveBeenCalledTimes(1);
	expect(client.getQueryData(["devices"])).toEqual({ value: "refreshed" });
	expect(fetch.mock.calls.filter(([url]) => url === "/api/first")).toHaveLength(2);
	client.clear();
});

it("starts unavailable when the browser is offline, then verifies the session and refreshes on returning online", async () => {
	const online = vi.spyOn(navigator, "onLine", "get").mockReturnValue(false);
	const fetch = vi.fn(async () => Response.json(session));
	vi.stubGlobal("fetch", fetch);
	const client = new QueryClient({ defaultOptions: { queries: { retry: false, gcTime: Infinity } } });
	const mutable = vi.fn(async () => ({ value: "refreshed" }));
	function Data() {
		useQuery({ queryKey: ["devices"], queryFn: mutable, initialData: { value: "old" }, staleTime: Infinity });
		return null;
	}
	render(
		<QueryClientProvider client={client}>
			<ServerConnectionProvider>
				<Probe />
				<Data />
			</ServerConnectionProvider>
		</QueryClientProvider>
	);
	expect(screen.getByText("Unavailable")).toBeInTheDocument();
	online.mockReturnValue(true);
	await act(async () => {
		window.dispatchEvent(new Event("online"));
	});
	await screen.findByText("Restored");
	expect(fetch).toHaveBeenCalledWith("/api/auth/session", expect.any(Object));
	expect(mutable).toHaveBeenCalledTimes(1);
	client.clear();
});
