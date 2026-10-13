import { afterEach, expect, it, vi } from "vitest";
import { fetchBootstrap, describeBootstrapError } from "./bootstrap";
import { ApiRequestError, ApiResponseError } from "./request";

afterEach(() => vi.unstubAllGlobals());

it("uses shared credentials and preserves bootstrap validation", async () => {
	const fetch = vi.fn().mockResolvedValue(
		Response.json({
			serverVersion: "0.7.0",
			protocol: { minimum: 1, maximum: 1, preferred: 1 },
			capabilities: [],
			isDevelopment: true
		})
	);
	vi.stubGlobal("fetch", fetch);
	expect((await fetchBootstrap()).isDevelopment).toBe(true);
	expect(fetch).toHaveBeenCalledWith("/api/bootstrap", expect.objectContaining({ credentials: "same-origin" }));
	fetch.mockResolvedValueOnce(Response.json({ serverVersion: "0.7.0", capabilities: [] }));
	await expect(fetchBootstrap()).rejects.toBeInstanceOf(ApiResponseError);
});

it("keeps missing endpoint advice and shared HTTP errors", async () => {
	vi.stubGlobal("fetch", vi.fn().mockResolvedValue(new Response(null, { status: 404 })));
	const error = await fetchBootstrap().catch(error => error);
	expect(error).toBeInstanceOf(ApiRequestError);
	expect(describeBootstrapError(error)).toContain("does not expose /api/bootstrap");
});

it("preserves cancellation and identifies unreadable JSON", async () => {
	const aborted = new DOMException("Synthetic cancellation", "AbortError");
	const fetch = vi.fn().mockRejectedValue(aborted);
	vi.stubGlobal("fetch", fetch);
	await expect(fetchBootstrap()).rejects.toBe(aborted);
	fetch.mockResolvedValueOnce(new Response("invalid JSON"));
	await expect(fetchBootstrap()).rejects.toBeInstanceOf(ApiResponseError);
});
