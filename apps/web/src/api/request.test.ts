import { afterEach, describe, expect, it, vi } from "vitest";
import { requestVoid } from "./request";

afterEach(() => vi.unstubAllGlobals());

describe("setup API errors", () => {
	it("preserves the field error and configured password requirements", async () => {
		vi.stubGlobal(
			"fetch",
			vi.fn().mockResolvedValue(
				new Response(
					JSON.stringify({
						error: "invalid_password",
						detail: "Use a password between 20 and 100 characters."
					}),
					{ status: 400 }
				)
			)
		);
		await expect(requestVoid("/api/setup", "creating the owner account", { method: "POST" })).rejects.toMatchObject({
			code: "invalid_password",
			status: 400,
			message: "Use a password between 20 and 100 characters."
		});
	});

	it("explains password rejection from servers without a detail field", async () => {
		vi.stubGlobal(
			"fetch",
			vi.fn().mockResolvedValue(new Response(JSON.stringify({ error: "invalid_password" }), { status: 400 }))
		);
		await expect(requestVoid("/api/setup", "creating the owner account", { method: "POST" })).rejects.toMatchObject({
			code: "invalid_password",
			message: expect.stringContaining("at least 12 characters")
		});
	});

	it("keeps the status fallback for an unreadable error response", async () => {
		vi.stubGlobal("fetch", vi.fn().mockResolvedValue(new Response("", { status: 503 })));
		await expect(requestVoid("/api/setup", "creating the owner account", { method: "POST" })).rejects.toMatchObject({
			code: null,
			status: 503,
			message: expect.stringContaining("Try again")
		});
	});
});
