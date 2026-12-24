import { sessionChangedEvent } from "./sessionEvents";

export const serverTransportEvent = "skillhold-http-transport";
let requestSequence = 0;
let lastTransportSequence = 0;
let lastFailureSequence = 0;

function reportTransport(reachable: boolean, sequence: number, endpoint: string) {
	// A slower request must not undo the result of a more recent request.
	const sessionCheck = endpoint === "/api/auth/session";
	if (sequence < lastTransportSequence && !(reachable && sessionCheck && sequence > lastFailureSequence)) return;
	lastTransportSequence = Math.max(lastTransportSequence, sequence);
	if (!reachable) lastFailureSequence = sequence;
	window.dispatchEvent(new CustomEvent(serverTransportEvent, { detail: { reachable, sessionCheck } }));
}

export class ApiRequestError extends Error {
	readonly status: number | null;
	readonly code: string | null;

	constructor(message: string, status: number | null = null, options?: ErrorOptions & { code?: string | null }) {
		super(message, options);
		this.name = "ApiRequestError";
		this.status = status;
		this.code = options?.code ?? null;
	}
}

export class ApiResponseError extends Error {
	constructor(message: string, options?: ErrorOptions) {
		super(message, options);
		this.name = "ApiResponseError";
	}
}

function operationLabel(operation: string): string {
	return operation.endsWith(".") ? operation : `${operation}.`;
}

function requestErrorMessage(operation: string, status: number): string {
	const label = operationLabel(operation);

	if (status === 401) {
		if (operation === "signing in") {
			return `The password was not accepted (HTTP 401). Check it and try again.`;
		}

		if (operation === "creating the owner account") {
			return `The bootstrap secret was not accepted (HTTP 401). Check it and try again.`;
		}

		return `Your session has expired or is not signed in (HTTP 401). ${label} Sign in again.`;
	}

	if (status === 403) {
		if (operation === "creating the owner account") {
			return `The bootstrap secret was not accepted (HTTP 403). Check it and try again.`;
		}

		return `The server did not authorize this request (HTTP 403). ${label} Refresh the page and sign in again if needed.`;
	}

	if (status === 409) {
		return `The server rejected this because its state changed (HTTP 409). ${label} Refresh and try again.`;
	}

	if (status === 429) {
		return `The server is limiting requests (HTTP 429). ${label} Wait a moment and try again.`;
	}

	if (status >= 500) {
		return `The server could not complete this request (HTTP ${status}). ${label} Try again.`;
	}

	return `The server rejected this request (HTTP ${status}). ${label} Check the form and try again.`;
}

async function request(endpoint: string, operation: string, init: RequestInit): Promise<Response> {
	const sequence = ++requestSequence;
	try {
		const response = await fetch(endpoint, {
			...init,
			credentials: "same-origin"
		});

		reportTransport(true, sequence, endpoint);
		if (!response.ok) {
			// The app checks the session again, so callers never handle an expired one themselves. Sign-in and setup
			// failures are answers to the form instead.
			if (
				(response.status === 401 || response.status === 403) &&
				!endpoint.startsWith("/api/auth/") &&
				!endpoint.startsWith("/api/setup")
			)
				window.dispatchEvent(new Event(sessionChangedEvent));
			let detail: string | undefined;
			let code: string | undefined;
			try {
				const problem: unknown = await response.json();
				if (problem && typeof problem === "object" && "detail" in problem && typeof problem.detail === "string") {
					detail = problem.detail;
				}
				if (problem && typeof problem === "object" && "error" in problem && typeof problem.error === "string") {
					code = problem.error;
				}
			} catch {
				/* Status-based errors also cover empty responses. */
			}
			const setupMessages: Record<string, string> = {
				invalid_password:
					"The password does not meet this server's length requirements. Use at least 12 characters.",
				setup_not_authorized:
					"The bootstrap secret was not accepted. Check the secret supplied by the server operator.",
				already_configured: "This server already has an owner account. Refresh the page to sign in.",
				invalid_request: "The setup request could not be read. Refresh the page and try again."
			};
			const setupMessage =
				operation === "creating the owner account" ? detail || setupMessages[code ?? ""] : undefined;
			throw new ApiRequestError(
				setupMessage ||
					(detail ? `${detail} (HTTP ${response.status}).` : requestErrorMessage(operation, response.status)),
				response.status,
				{ code }
			);
		}

		return response;
	} catch (error) {
		if (error instanceof ApiRequestError) {
			throw error;
		}

		if (error instanceof DOMException && error.name === "AbortError") {
			throw error;
		}

		reportTransport(false, sequence, endpoint);
		throw new ApiRequestError(
			`The server could not be reached while ${operationLabel(operation)} Check that it is running and try again.`,
			null,
			{ cause: error }
		);
	}
}

export async function requestJson<T>(
	endpoint: string,
	operation: string,
	init: RequestInit,
	parse: (value: unknown) => T
): Promise<T> {
	const response = await request(endpoint, operation, init);
	let payload: unknown;

	try {
		payload = await response.json();
	} catch (error) {
		throw new ApiResponseError(`The server returned unreadable JSON for ${operation}.`, {
			cause: error
		});
	}

	return parse(payload);
}

export function postJson<T>(
	endpoint: string,
	operation: string,
	body: unknown,
	csrfToken: string,
	parse: (value: unknown) => T
): Promise<T> {
	return requestJson(
		endpoint,
		operation,
		{
			method: "POST",
			headers: { "Content-Type": "application/json", "X-CSRF-Token": csrfToken },
			body: JSON.stringify(body)
		},
		parse
	);
}

export async function requestVoid(endpoint: string, operation: string, init: RequestInit): Promise<void> {
	await request(endpoint, operation, init);
}

export async function requestBytes(endpoint: string, operation: string, init: RequestInit = {}): Promise<Uint8Array> {
	return new Uint8Array(await (await request(endpoint, operation, init)).arrayBuffer());
}

export function describeApiError(error: unknown): string {
	if (typeof error === "string") return error;
	if (error instanceof ApiRequestError || error instanceof ApiResponseError) {
		return error.message;
	}

	if (error instanceof Error) {
		return error.message;
	}

	return "The server could not be reached. Check that it is running and try again.";
}

export function isNetworkError(error: unknown): boolean {
	return error instanceof ApiRequestError && error.status === null;
}

/**
 * What to say about a failed action. A lost connection leaves its result unknown, and says nothing while the outage
 * banner is up.
 */
export function describeActionError(
	error: unknown,
	isUnavailable: boolean,
	interrupted = "The connection interrupted this action. Retry to check its result."
): string | null {
	if (!error) return null;
	if (!isNetworkError(error)) return describeApiError(error);
	return isUnavailable ? null : interrupted;
}
