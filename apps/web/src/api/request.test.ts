import { afterEach, describe, expect, it, vi } from "vitest";
import { ApiRequestError, describeActionError, isNetworkError, requestVoid, serverTransportEvent } from "./request";
import { sessionChangedEvent } from "./sessionEvents";

afterEach(() => {
	vi.unstubAllGlobals();
	vi.restoreAllMocks();
});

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

it.each([401, 403, 409, 503])("treats HTTP %s as reachable and preserves the operation error", async status => {
	const dispatch = vi.spyOn(window, "dispatchEvent");
	vi.stubGlobal("fetch", vi.fn().mockResolvedValue(new Response("", { status })));
	const error = await requestVoid("/api/synthetic", "loading synthetic data", {}).catch(error => error);
	expect(isNetworkError(error)).toBe(false);
	expect(error).toMatchObject({ status });
	const events = dispatch.mock.calls.map(([event]) => event).filter(event => event.type === serverTransportEvent);
	expect(events).toHaveLength(1);
	expect((events[0] as CustomEvent).detail).toMatchObject({ reachable: true });
});

it("reports transport failures but ignores cancelled requests", async () => {
	const dispatch = vi.spyOn(window, "dispatchEvent");
	vi.stubGlobal(
		"fetch",
		vi
			.fn()
			.mockRejectedValueOnce(new TypeError("Synthetic connection loss"))
			.mockRejectedValueOnce(new DOMException("Cancelled", "AbortError"))
	);
	const error = await requestVoid("/api/synthetic", "loading synthetic data", {}).catch(error => error);
	expect(isNetworkError(error)).toBe(true);
	await expect(requestVoid("/api/synthetic", "loading synthetic data", {})).rejects.toMatchObject({ name: "AbortError" });
	const events = dispatch.mock.calls.map(([event]) => event).filter(event => event.type === serverTransportEvent);
	expect(events).toHaveLength(1);
	expect((events[0] as CustomEvent).detail).toMatchObject({ reachable: false });
});

it.each([true, false])("does not let an older request overwrite a newer reachability result: %s", async olderSucceeds => {
	const dispatch = vi.spyOn(window, "dispatchEvent");
	let complete!: (response: Response) => void;
	let fail!: (error: Error) => void;
	const older = new Promise<Response>((resolve, reject) => {
		complete = resolve;
		fail = reject;
	});
	const fetch = vi.fn().mockReturnValueOnce(older);
	if (olderSucceeds) fetch.mockRejectedValueOnce(new TypeError("Synthetic connection loss"));
	else fetch.mockResolvedValueOnce(new Response());
	vi.stubGlobal("fetch", fetch);
	const pending = requestVoid("/api/older", "loading older data", {}).catch(error => error);
	await requestVoid("/api/newer", "loading newer data", {}).catch(() => {});
	if (olderSucceeds) complete(new Response());
	else fail(new TypeError("Synthetic old connection loss"));
	await pending;
	const events = dispatch.mock.calls.map(([event]) => event).filter(event => event.type === serverTransportEvent);
	expect(events).toHaveLength(1);
	expect((events[0] as CustomEvent).detail).toMatchObject({ reachable: !olderSucceeds });
});

it("accepts a slower session probe when newer responses also confirm reachability", async () => {
	const dispatch = vi.spyOn(window, "dispatchEvent");
	let complete!: (response: Response) => void;
	vi.stubGlobal(
		"fetch",
		vi
			.fn()
			.mockImplementationOnce(
				() =>
					new Promise<Response>(resolve => {
						complete = resolve;
					})
			)
			.mockResolvedValueOnce(new Response())
	);
	const probe = requestVoid("/api/auth/session", "checking your session", {});
	await requestVoid("/api/synthetic", "loading data", {});
	complete(new Response());
	await probe;
	const events = dispatch.mock.calls.map(([event]) => event).filter(event => event.type === serverTransportEvent);
	expect(events).toHaveLength(2);
	expect((events[1] as CustomEvent).detail).toEqual({ reachable: true, sessionCheck: true });
});

it.each([
	["/api/library/skills", 401, 1],
	["/api/devices", 403, 1],
	["/api/devices", 409, 0],
	["/api/auth/login", 401, 0],
	["/api/auth/logout", 401, 0],
	["/api/setup", 403, 0]
])("%s failing with HTTP %s asks for %s session checks", async (endpoint, status, checks) => {
	const dispatch = vi.spyOn(window, "dispatchEvent");
	vi.stubGlobal("fetch", vi.fn().mockResolvedValue(new Response("", { status })));
	await expect(requestVoid(endpoint, "loading synthetic data", {})).rejects.toMatchObject({ status });
	expect(dispatch.mock.calls.filter(([event]) => event.type === sessionChangedEvent)).toHaveLength(checks);
});

it("describes failed actions, leaving outages to the connection banner", () => {
	const lost = new ApiRequestError("Synthetic connection loss");
	expect(describeActionError(null, false)).toBeNull();
	expect(describeActionError(new ApiRequestError("Synthetic refusal", 409), true)).toBe("Synthetic refusal");
	expect(describeActionError(lost, false, "Submit again.")).toBe("Submit again.");
	expect(describeActionError(lost, true)).toBeNull();
});
