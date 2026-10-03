import type { components } from '@skillhold/api-client';
import { requestJson } from './request';
export type DeploymentState = components['schemas']['DeploymentStateResponse'];
export type DeploymentRequest = components['schemas']['SetDeploymentRequest'];
export type LocalCommand = components['schemas']['LocalSkillCommandRequest'];
export type LocalResult = components['schemas']['LocalSkillCommandResponse'];
export type LocalInventory = components['schemas']['LocalSkillInventoryItem'];
function parse<T>(value: unknown): T {
  if (typeof value !== 'object' || value === null)
    throw new Error('The server returned an invalid deployment response.');
  return value as T;
}
const endpoint = (id: string) => `/api/devices/${encodeURIComponent(id)}/deployment`;
export function fetchDeployments(id: string, signal?: AbortSignal): Promise<DeploymentState> {
  return requestJson(`${endpoint(id)}/`, 'loading target inventory', { signal }, (value) => {
    const state = parse<DeploymentState>(value);
    if (![state.targets, state.localSkills, state.desired, state.observed].every(Array.isArray))
      throw new Error('The server returned invalid target inventory.');
    return state;
  });
}
function post<T>(url: string, body: unknown, csrfToken: string): Promise<T> {
  return requestJson(
    url,
    'updating device skills',
    {
      method: 'POST',
      headers: { 'Content-Type': 'application/json', 'X-CSRF-Token': csrfToken },
      body: JSON.stringify(body),
    },
    parse<T>,
  );
}
export function setDeployment(
  id: string,
  target: string,
  skill: string,
  request: DeploymentRequest,
  csrf: string,
) {
  return post<components['schemas']['DeploymentSelection']>(
    `${endpoint(id)}/targets/${encodeURIComponent(target)}/skills/${encodeURIComponent(skill)}`,
    request,
    csrf,
  );
}
export async function localCommand(
  id: string,
  request: LocalCommand,
  csrf: string,
): Promise<LocalResult> {
  const result = await post<LocalResult>(`${endpoint(id)}/local-commands`, request, csrf);
  if (result.status !== 'ok')
    throw new Error(
      `Local action ${result.status}: ${result.errorCode ?? 'The device rejected the request. Reload its metadata before trying again.'}`,
    );
  return result;
}
export function deviceOnline(state: DeploymentState | undefined): boolean {
  return (
    state?.lastReportedAt != null && Date.now() - new Date(state.lastReportedAt).getTime() < 90_000
  );
}
