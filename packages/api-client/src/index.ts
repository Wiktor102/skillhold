import type { components } from "./schema";

export type BootstrapResponse = components["schemas"]["BootstrapResponse"];
export type ProtocolRange = components["schemas"]["ProtocolRange"];
export type SetupStatusResponse = components["schemas"]["SetupStatusResponse"];
export type SetupRequest = components["schemas"]["SetupRequest"];
export type LoginRequest = components["schemas"]["LoginRequest"];
export type SessionResponse = components["schemas"]["SessionResponse"];
export type BeginPairingRequest = components["schemas"]["BeginPairingRequest"];
export type BeginPairingResponse = components["schemas"]["BeginPairingResponse"];
export type PairingStatusResponse = components["schemas"]["PairingStatusResponse"];
export type ClaimPairingResponse = components["schemas"]["ClaimPairingResponse"];
export type DeviceSummaryResponse = components["schemas"]["DeviceSummaryResponse"];
export type PendingPairingSummaryResponse =
  components["schemas"]["PendingPairingSummaryResponse"];
export type DeviceListResponse = components["schemas"]["DeviceListResponse"];
export type HeartbeatRequest = components["schemas"]["HeartbeatRequest"];
export type HeartbeatResponse = components["schemas"]["HeartbeatResponse"];
export type RotateCredentialResponse = components["schemas"]["RotateCredentialResponse"];
export type AuditEventResponse = components["schemas"]["AuditEventResponse"];
export type AuditEventListResponse = components["schemas"]["AuditEventListResponse"];
export type StreamEntry = components["schemas"]["StreamEntry"];
export type StreamSettingsResponse = components["schemas"]["StreamSettingsResponse"];
export type UpdateStreamSettingsRequest = components["schemas"]["UpdateStreamSettingsRequest"];

export async function getBootstrap(
  signal?: AbortSignal,
  fetchImplementation: typeof fetch = fetch,
): Promise<BootstrapResponse> {
  const response = await fetchImplementation("/api/bootstrap", {
    headers: { Accept: "application/json" },
    signal,
  });

  if (!response.ok) {
    throw new Error(`Bootstrap request failed with HTTP ${response.status}.`);
  }

  return (await response.json()) as BootstrapResponse;
}
