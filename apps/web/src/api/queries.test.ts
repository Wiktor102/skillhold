import { QueryClient, QueryObserver } from "@tanstack/react-query";
import { afterEach, expect, it, vi } from "vitest";
import { currentSessionQuery, historyQuery, recentChangesQuery, refreshResources, snapshotQuery } from "./queries";

afterEach(() => vi.unstubAllGlobals());

it("cancels a shared resource request when its query is cancelled", async () => {
	const client = new QueryClient();
	let signal: AbortSignal | undefined;
	vi.stubGlobal(
		"fetch",
		vi.fn((_url: string, init: RequestInit) => {
			signal = init.signal as AbortSignal;
			return new Promise((_resolve, reject) =>
				signal?.addEventListener("abort", () => reject(new DOMException("Aborted", "AbortError")))
			);
		})
	);
	const request = client.fetchQuery(recentChangesQuery).catch(() => undefined);
	await client.cancelQueries({ queryKey: recentChangesQuery.queryKey });
	expect(signal?.aborted).toBe(true);
	await request;
	client.clear();
});

it("refreshes changing data and unfinished versions, but not a version that loaded", async () => {
	const client = new QueryClient();
	let failing = true;
	const requests: string[] = [];
	vi.stubGlobal(
		"fetch",
		vi.fn((url: string, init?: RequestInit) => {
			requests.push(url);
			if (url.endsWith("=failed") && failing) return Promise.resolve(Response.json({}, { status: 500 }));
			if (url.endsWith("=interrupted") && failing)
				return new Promise((_resolve, reject) =>
					init?.signal?.addEventListener("abort", () => reject(new DOMException("Aborted", "AbortError")))
				);
			return Promise.resolve(
				Response.json({
					skillId: "skill",
					revisionId: "any",
					name: "skill",
					isTombstone: false,
					files: [],
					revisions: []
				})
			);
		})
	);
	const session = vi.fn(async () => ({ isAuthenticated: true, expiresAt: null, csrfToken: "csrf" }));
	const versions = ["loaded", "failed", "interrupted"].map(id => new QueryObserver(client, snapshotQuery("skill", id)));
	const observers = [
		...versions,
		new QueryObserver(client, historyQuery("skill")),
		new QueryObserver(client, recentChangesQuery),
		new QueryObserver(client, { ...currentSessionQuery, queryFn: session })
	];
	const stop = observers.map(observer => observer.subscribe(() => {}));
	await vi.waitFor(() =>
		expect(versions.map(item => item.getCurrentResult().status)).toEqual(["success", "error", "pending"])
	);
	await vi.waitFor(() => expect(client.isFetching()).toBe(1));
	// Saving cancels what is loading for the skill, which leaves this version without data or an error.
	await client.cancelQueries({ queryKey: ["library", "skill"] });
	requests.length = 0;
	failing = false;
	await refreshResources(client, "library");
	expect(requests.sort()).toEqual([
		"/api/library/skills/skill/history",
		"/api/library/skills/skill/snapshot?revisionId=failed",
		"/api/library/skills/skill/snapshot?revisionId=interrupted"
	]);
	expect(versions.every(item => item.getCurrentResult().isSuccess)).toBe(true);
	expect(session).toHaveBeenCalledTimes(1);
	stop.forEach(unsubscribe => unsubscribe());
	client.clear();
});
