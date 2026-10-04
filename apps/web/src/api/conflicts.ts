import type { components } from '@skillhold/api-client';
import { readDashboard } from './activity';
import { requestJson } from './request';
type Schema = components['schemas'];
export type Snapshot = Schema['DeviceLibrarySnapshotResponse'];
export type Conflict = Schema['LibraryConflictResponse'];
export const fetchConflicts = (signal?: AbortSignal) =>
  readDashboard<Schema['LibraryConflictListResponse']>('/api/library/conflicts', signal);
export async function fetchVariants(conflict: Conflict, signal?: AbortSignal) {
  const detail = await readDashboard<Schema['LibrarySkillDetail']>(
    `/api/library/skills/${conflict.skillId}`,
    signal,
  );
  const [canonical, incoming] = await Promise.all(
    [detail.skill.revisionId, conflict.incomingRevisionId].map((revision) =>
      readDashboard<Snapshot>(
        `/api/library/skills/${conflict.skillId}/snapshot?revisionId=${revision}`,
        signal,
      ),
    ),
  );
  return { canonical, incoming, files: detail.files };
}
export async function resolveConflict(
  id: string,
  request: Schema['ResolveLibraryConflictRequest'],
  csrfToken: string,
) {
  const result = await requestJson<Schema['LibraryMutationResponse']>(
    `/api/library/conflicts/${id}/resolve`,
    'resolving conflict',
    {
      method: 'POST',
      headers: { 'Content-Type': 'application/json', 'X-CSRF-Token': csrfToken },
      body: JSON.stringify(request),
    },
    (value) => value as Schema['LibraryMutationResponse'],
  );
  if (result.outcome === 'conflict')
    throw new Error('The canonical skill changed. Refresh variants before resolving again.');
  if (!['resolved', 'created-from-conflict'].includes(result.outcome))
    throw new Error(
      'The server did not confirm resolution. Refresh conflicts before trying again.',
    );
  return result;
}
