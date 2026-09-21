import type { components } from "./schema";

export type BootstrapResponse = components["schemas"]["BootstrapResponse"];
export type ProtocolRange = components["schemas"]["ProtocolRange"];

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
