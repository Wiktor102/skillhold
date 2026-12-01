import type { BootstrapResponse } from "@skillhold/api-client";
import { requestJson, ApiRequestError, ApiResponseError } from "./request";

export const BOOTSTRAP_ENDPOINT = "/api/bootstrap";

type ProtocolShape = BootstrapResponse["protocol"];

function isRecord(value: unknown): value is Record<string, unknown> {
	return typeof value === "object" && value !== null;
}

function isProtocol(value: unknown): value is ProtocolShape {
	if (!isRecord(value)) {
		return false;
	}

	return Number.isInteger(value.minimum) && Number.isInteger(value.maximum) && Number.isInteger(value.preferred);
}

function isBootstrapResponse(value: unknown): value is BootstrapResponse {
	if (!isRecord(value)) {
		return false;
	}

	return (
		typeof value.serverVersion === "string" &&
		(value.publicUrl == null || typeof value.publicUrl === "string") &&
		isProtocol(value.protocol) &&
		Array.isArray(value.capabilities) &&
		value.capabilities.every(capability => typeof capability === "string")
	);
}

export function parseBootstrapResponse(value: unknown): BootstrapResponse {
	if (!isBootstrapResponse(value)) {
		throw new ApiResponseError(
			"The server returned an invalid bootstrap response. Expected serverVersion, protocol, and capabilities."
		);
	}

	return value;
}

export function fetchBootstrap(signal?: AbortSignal): Promise<BootstrapResponse> {
	return requestJson(
		BOOTSTRAP_ENDPOINT,
		"loading the bootstrap response",
		{
			headers: { Accept: "application/json" },
			signal
		},
		parseBootstrapResponse
	);
}

export function describeBootstrapError(error: unknown): string {
	if (error instanceof ApiRequestError) {
		if (error.status === 404) {
			return "The server does not expose /api/bootstrap. Check the server URL and version, then try again.";
		}

		if (error.status !== null) {
			return `${error.message} Confirm the server URL and try again.`;
		}

		return error.message;
	}

	if (error instanceof ApiResponseError) {
		return error.message;
	}

	return "The server could not be reached. Check that it is running and try again.";
}
