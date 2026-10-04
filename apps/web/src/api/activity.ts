import type { components } from '@skillhold/api-client';
import { requestJson } from './request';

type Schema = components['schemas'];
export function readDashboard<T>(endpoint: string, signal?: AbortSignal): Promise<T> {
  return requestJson(endpoint, 'loading dashboard data', { signal }, (value) => value as T);
}
function fetchRecentChanges(signal?: AbortSignal) {
  return readDashboard<Schema['LibraryChangeListResponse']>(
    '/api/library/changes?recent=true&limit=200',
    signal,
  );
}
export async function fetchActivity(signal?: AbortSignal) {
  const [changes, library, devices, localActivity] = await Promise.all([
    fetchRecentChanges(signal),
    readDashboard<Schema['LibraryListResponse']>('/api/library/skills', signal),
    readDashboard<Schema['DeviceListResponse']>('/api/devices', signal),
    readDashboard<Schema['LocalActivityListResponse']>('/api/activity/local?limit=200', signal),
  ]);
  const deployments = await Promise.all(
    devices.devices
      .filter((device) => !device.revokedAt)
      .map(async (device) => ({
        device,
        state: await readDashboard<Schema['DeploymentStateResponse']>(
          `/api/devices/${device.deviceId}/deployment`,
          signal,
        ),
      })),
  );
  return { changes, library, devices, deployments, localActivity };
}
export function fetchSettings(signal?: AbortSignal) {
  return Promise.all([
    readDashboard<Schema['BootstrapResponse']>('/api/bootstrap', signal),
    readDashboard<Schema['LibraryWatcherStatusResponse']>('/api/library/watcher', signal),
  ]);
}
