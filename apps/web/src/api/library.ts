import type { components } from '@skillhold/api-client';
import { requestJson, ApiResponseError } from './request';

type Schema = components['schemas'];
export type LibraryFileInput = Schema['LibraryFileInput'];
export type LibrarySnapshot = Schema['DeviceLibrarySnapshotResponse'];
export type LibraryMutation = Schema['LibraryMutationResponse'];
const root = '/api/library';
function json<T>(url: string, init: RequestInit = {}): Promise<T> {
  return requestJson(url, 'accessing the library', init, (value) => {
    if (!value || typeof value !== 'object')
      throw new ApiResponseError('The library response was invalid.');
    const record = value as Record<string, unknown>;
    if (
      init.method === 'POST' &&
      (typeof record.operationId !== 'string' ||
        typeof record.skillId !== 'string' ||
        !['published', 'conflict'].includes(String(record.outcome)))
    )
      throw new ApiResponseError(
        'The library mutation response was invalid. Your draft is retained; retry the operation.',
      );
    if (
      url.includes('/snapshot') &&
      (typeof record.revisionId !== 'string' ||
        typeof record.name !== 'string' ||
        !Array.isArray(record.files) ||
        !record.files.every(
          (file) =>
            file &&
            typeof file === 'object' &&
            typeof file.relativePath === 'string' &&
            typeof file.contentBase64 === 'string' &&
            typeof file.isExecutable === 'boolean',
        ))
    )
      throw new ApiResponseError('The skill snapshot was invalid.');
    if (url.includes('/history') && !Array.isArray(record.revisions))
      throw new ApiResponseError('The skill history was invalid.');
    if (url.includes('/skills?') && !Array.isArray(record.skills))
      throw new ApiResponseError('The skill list was invalid.');
    return value as T;
  });
}
export function listSkills(includeDeleted = false, signal?: AbortSignal) {
  return json<Schema['LibraryListResponse']>(`${root}/skills?includeDeleted=${includeDeleted}`, {
    signal,
  });
}
export function getSkill(id: string, signal?: AbortSignal) {
  return json<Schema['LibrarySkillDetail']>(`${root}/skills/${encodeURIComponent(id)}`, { signal });
}
export function getHistory(id: string, signal?: AbortSignal) {
  return json<Schema['LibraryHistoryResponse']>(
    `${root}/skills/${encodeURIComponent(id)}/history`,
    { signal },
  );
}
export function getSnapshot(id: string, revisionId?: string, signal?: AbortSignal) {
  return json<LibrarySnapshot>(
    `${root}/skills/${encodeURIComponent(id)}/snapshot${revisionId ? `?revisionId=${encodeURIComponent(revisionId)}` : ''}`,
    { signal },
  );
}
export function mutateLibrary(
  endpoint: string,
  body:
    | Schema['CreateSkillRequest']
    | Schema['PublishSkillRevisionRequest']
    | Schema['RenameSkillRequest']
    | Schema['DeleteSkillRequest']
    | Schema['RestoreSkillRequest']
    | Schema['ImportSkillArchiveRequest'],
  csrfToken: string,
) {
  return json<LibraryMutation>(`${root}/${endpoint}`, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json', 'X-CSRF-Token': csrfToken },
    body: JSON.stringify(body),
  });
}
export function exportUrl(id: string, revisionId?: string) {
  return `${root}/skills/${encodeURIComponent(id)}/export${revisionId ? `?revisionId=${encodeURIComponent(revisionId)}` : ''}`;
}
