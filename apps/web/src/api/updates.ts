import type { components } from '@skillhold/api-client';
import { requestJson } from './request';
export type ReleaseCatalog = components['schemas']['ReleaseCatalogResponse'];
export type ReleaseSummary = components['schemas']['ReleaseSummaryResponse'];
export type UpdateJobs = components['schemas']['UpdateJobListResponse'];
export type UpdateJob = components['schemas']['UpdateJobResponse'];
export type CreateUpdates = components['schemas']['CreateUpdateJobsRequest'];
function parse<T>(value: unknown): T {
  if (typeof value !== 'object' || value === null)
    throw new Error('The server returned an invalid update response.');
  return value as T;
}
export function fetchReleases(signal?: AbortSignal): Promise<ReleaseCatalog> {
  return requestJson('/api/releases', 'loading trusted releases', { signal }, (value) => {
    const catalog = parse<ReleaseCatalog>(value);
    if (!Array.isArray(catalog.releases))
      throw new Error('The server returned an invalid release catalog.');
    return catalog;
  });
}
export function fetchUpdates(signal?: AbortSignal): Promise<UpdateJobs> {
  return requestJson('/api/updates', 'loading update jobs', { signal }, (value) => {
    const result = parse<UpdateJobs>(value);
    if (!Array.isArray(result.jobs)) throw new Error('The server returned invalid update jobs.');
    return result;
  });
}
function post<T>(endpoint: string, body: unknown, csrf: string): Promise<T> {
  return requestJson(
    endpoint,
    'updating clients',
    {
      method: 'POST',
      headers: { 'Content-Type': 'application/json', 'X-CSRF-Token': csrf },
      body: JSON.stringify(body),
    },
    parse<T>,
  );
}
export const createUpdates = (body: CreateUpdates, csrf: string) =>
  post<UpdateJobs>('/api/updates', body, csrf);
export const cancelUpdate = (id: string, csrf: string) =>
  post<UpdateJob>(`/api/updates/${encodeURIComponent(id)}/cancel`, {}, csrf);
