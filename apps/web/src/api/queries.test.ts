import { QueryClient } from "@tanstack/react-query";
import { afterEach, expect, it, vi } from "vitest";
import { recentChangesQuery } from "./queries";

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
