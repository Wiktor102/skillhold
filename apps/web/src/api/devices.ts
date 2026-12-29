import type { DeviceListResponse, DeviceSummaryResponse, PendingPairingSummaryResponse } from "@skillhold/api-client";
import { requestJson, requestVoid } from "./request";

export type {
	DeviceListResponse,
	DeviceSummaryResponse as DeviceSummary,
	PendingPairingSummaryResponse as PendingPairingSummary
} from "@skillhold/api-client";

export const DEVICES_ENDPOINT = "/api/devices";

export function platformName(platform: string) {
	return /^win/i.test(platform) ? "Windows" : /^linux/i.test(platform) ? "Linux" : platform;
}

export function isRevoked(device: DeviceSummaryResponse) {
	return device.revokedAt !== null || device.state.toLowerCase() === "revoked";
}

function isRecord(value: unknown): value is Record<string, unknown> {
	return typeof value === "object" && value !== null;
}

function isString(value: unknown): value is string {
	return typeof value === "string";
}

function isNullableString(value: unknown): value is string | null {
	return value === null || isString(value);
}

function isStringArray(value: unknown): value is string[] {
	return Array.isArray(value) && value.every(isString);
}

function isDeviceSummary(value: unknown): value is DeviceSummaryResponse {
	return (
		isRecord(value) &&
		isString(value.deviceId) &&
		isString(value.name) &&
		isString(value.platform) &&
		isString(value.agentVersion) &&
		isString(value.state) &&
		Number.isInteger(value.negotiatedProtocol) &&
		isStringArray(value.capabilities) &&
		isString(value.createdAt) &&
		isNullableString(value.lastSeenAt) &&
		isNullableString(value.revokedAt) &&
		(value.credentialExpiresAt === undefined || isNullableString(value.credentialExpiresAt))
	);
}

function isPendingPairingSummary(value: unknown): value is PendingPairingSummaryResponse {
	return (
		isRecord(value) &&
		isString(value.pairingId) &&
		isString(value.name) &&
		isString(value.platform) &&
		isString(value.agentVersion) &&
		isString(value.displayCode) &&
		Number.isInteger(value.negotiatedProtocol) &&
		isStringArray(value.capabilities) &&
		isString(value.createdAt) &&
		isString(value.expiresAt) &&
		isString(value.state) &&
		(value.recoverDeviceId === undefined || isNullableString(value.recoverDeviceId))
	);
}

export function parseDeviceListResponse(value: unknown): DeviceListResponse {
	if (
		!isRecord(value) ||
		!Array.isArray(value.devices) ||
		!value.devices.every(isDeviceSummary) ||
		!Array.isArray(value.pairings) ||
		!value.pairings.every(isPendingPairingSummary)
	) {
		throw new Error("The server returned an invalid devices response.");
	}

	return {
		devices: value.devices,
		pairings: value.pairings
	};
}

export function fetchDevices(signal?: AbortSignal): Promise<DeviceListResponse> {
	return requestJson(
		DEVICES_ENDPOINT,
		"loading devices",
		{ headers: { Accept: "application/json" }, signal },
		parseDeviceListResponse
	);
}

function postWithCsrf(endpoint: string, operation: string, csrfToken: string): Promise<void> {
	return requestVoid(endpoint, operation, {
		method: "POST",
		headers: {
			Accept: "application/json",
			"X-CSRF-Token": csrfToken
		}
	});
}

export function approvePairing(pairingId: string, csrfToken: string): Promise<void> {
	return postWithCsrf(`/api/pairings/${encodeURIComponent(pairingId)}/approve`, "approving the device pairing", csrfToken);
}

export function rejectPairing(pairingId: string, csrfToken: string): Promise<void> {
	return postWithCsrf(`/api/pairings/${encodeURIComponent(pairingId)}/reject`, "rejecting the device pairing", csrfToken);
}

export function revokeDevice(deviceId: string, csrfToken: string): Promise<void> {
	return postWithCsrf(`/api/devices/${encodeURIComponent(deviceId)}/revoke`, "revoking the device credential", csrfToken);
}
