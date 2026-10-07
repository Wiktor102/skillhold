import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { afterEach, expect, it, vi } from 'vitest';
import type { DeviceSummary } from '../api/devices';
import { ClientUpdates } from './ClientUpdates';
import { updateEligibility } from '../api/updateEligibility';
const device: DeviceSummary = {
  deviceId: '00000000-0000-0000-0000-000000000001',
  name: 'Synthetic Linux',
  platform: 'linux-x64',
  agentVersion: '0.6.0',
  state: 'offline',
  capabilities: ['remote-updates-v1'],
  negotiatedProtocol: 1,
  createdAt: '2026-10-01T00:00:00Z',
  lastSeenAt: null,
  revokedAt: null,
};
const release = {
  releaseId: 'synthetic-release',
  version: '0.7.0',
  trustKeyId: 'fixture-key',
  protocolMinimum: 1,
  protocolMaximum: 1,
  artifacts: [
    {
      component: 'client',
      platform: 'linux',
      architecture: 'x64',
      fileName: 'agent.zip',
      sha256: 'synthetic-hash',
      sizeBytes: 1,
    },
  ],
};
const job = {
  jobId: 'synthetic-job',
  operationId: 'synthetic-operation',
  deviceId: device.deviceId,
  releaseId: release.releaseId,
  version: release.version,
  state: 'queued',
  checkpoint: 0,
  errorCode: null,
  observedVersion: null,
  localHealthy: false,
  createdAt: '2026-10-07T00:00:00Z',
  updatedAt: '2026-10-07T00:00:00Z',
};
afterEach(() => {
  cleanup();
  vi.unstubAllGlobals();
});
function mount(
  devices = [device],
  handler?: (url: string, init?: RequestInit) => Response | Promise<Response>,
  onSessionExpired = vi.fn(),
) {
  const fetch = vi.fn(async (url: string, init?: RequestInit) => {
    if (handler && (init?.method === 'POST' || url === '/api/updates')) return handler(url, init);
    return new Response(
      JSON.stringify(
        url === '/api/releases' ? { releases: [release], unavailableReason: null } : { jobs: [] },
      ),
    );
  });
  vi.stubGlobal('fetch', fetch);
  render(
    <QueryClientProvider
      client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}
    >
      <ClientUpdates
        devices={devices}
        csrfToken="synthetic-csrf"
        onSessionExpired={onSessionExpired}
      />
    </QueryClientProvider>,
  );
  return fetch;
}
async function select() {
  await waitFor(() => expect(screen.getByRole('combobox')).toBeEnabled());
  fireEvent.change(screen.getByRole('combobox'), { target: { value: release.releaseId } });
  fireEvent.click(screen.getByRole('checkbox', { name: /Synthetic Linux/ }));
}
it('filters incompatible devices and keeps offline devices eligible', async () => {
  mount([
    device,
    { ...device, deviceId: 'other', name: 'Old client', capabilities: [] },
    { ...device, deviceId: 'wrong', name: 'Wrong protocol', negotiatedProtocol: 2 },
    { ...device, deviceId: 'same', name: 'Already current', agentVersion: '0.7.0' },
  ]);
  await select();
  expect(screen.getByRole('checkbox', { name: /Old client/ })).toBeDisabled();
  expect(screen.getByRole('checkbox', { name: /Wrong protocol/ })).toBeDisabled();
  expect(screen.getByRole('checkbox', { name: /Already current/ })).toBeDisabled();
  expect(screen.getByRole('button', { name: 'Update selected devices' })).toBeEnabled();
});
it('queues an offline device once on repeated clicks with CSRF', async () => {
  let resolve!: (value: Response) => void;
  const fetch = mount([device], (_url, init) =>
    init?.method === 'POST'
      ? new Promise<Response>((done) => {
          resolve = done;
        })
      : new Response(JSON.stringify({ jobs: [] })),
  );
  await select();
  const button = screen.getByRole('button', { name: 'Update selected devices' });
  fireEvent.click(button);
  fireEvent.click(button);
  await waitFor(() =>
    expect(fetch.mock.calls.filter((call) => call[1]?.method === 'POST')).toHaveLength(1),
  );
  const request = fetch.mock.calls.find((call) => call[1]?.method === 'POST')!;
  expect(request[1]?.headers).toMatchObject({ 'X-CSRF-Token': 'synthetic-csrf' });
  expect(JSON.parse(request[1]?.body as string)).toMatchObject({
    releaseId: release.releaseId,
    deviceIds: [device.deviceId],
  });
  resolve(new Response(JSON.stringify({ jobs: [job] })));
  expect(await screen.findByText('Queued. Starts when the client connects.')).toBeInTheDocument();
  expect(screen.getByRole('checkbox', { name: /Synthetic Linux/ })).toBeDisabled();
});
it('retries an uncertain response with the original operation id', async () => {
  let posts = 0;
  const fetch = mount([device], (_url, init) => {
    if (init?.method !== 'POST') return new Response(JSON.stringify({ jobs: [] }));
    if (++posts === 1) throw new TypeError('Synthetic disconnected response');
    return new Response(JSON.stringify({ jobs: [job] }));
  });
  await select();
  fireEvent.click(screen.getByRole('button', { name: 'Update selected devices' }));
  await screen.findByRole('alert');
  fireEvent.click(screen.getByRole('button', { name: 'Update selected devices' }));
  await screen.findByText('Queued. Starts when the client connects.');
  const bodies = fetch.mock.calls
    .filter((call) => call[1]?.method === 'POST')
    .map((call) => JSON.parse(call[1]?.body as string));
  expect(bodies[0]).toEqual(bodies[1]);
});
it('cancels queued jobs and refreshes durable state', async () => {
  let cancelled = false;
  const fetch = mount([device], (_url, init) => {
    if (init?.method === 'POST') {
      cancelled = true;
      return new Response(JSON.stringify({ ...job, state: 'cancelled' }));
    }
    return new Response(
      JSON.stringify({ jobs: [{ ...job, state: cancelled ? 'cancelled' : 'queued' }] }),
    );
  });
  fireEvent.click(await screen.findByRole('button', { name: 'Cancel queued update' }));
  await screen.findByText('cancelled');
  expect(fetch.mock.calls.some((call) => call[0] === '/api/updates/synthetic-job/cancel')).toBe(
    true,
  );
  expect(screen.queryByRole('button', { name: 'Cancel queued update' })).not.toBeInTheDocument();
});
it('propagates expired sessions and shows actionable errors', async () => {
  const expired = vi.fn();
  mount([device], () => new Response('{}', { status: 401 }), expired);
  expect(await screen.findByRole('alert')).toHaveTextContent('Sign in again');
  await waitFor(() => expect(expired).toHaveBeenCalled());
});
it('shows reported version, rollback and local health separately', async () => {
  mount(
    [device],
    () =>
      new Response(
        JSON.stringify({
          jobs: [
            {
              ...job,
              state: 'rolled-back',
              observedVersion: '0.6.0',
              localHealthy: true,
              errorCode: 'health-timeout',
            },
          ],
        }),
      ),
  );
  expect(await screen.findByText('Rolled back · restored 0.6.0')).toBeInTheDocument();
  expect(screen.queryByText(/Waiting for server acknowledgement/)).not.toBeInTheDocument();
  expect(screen.getByText(/health-timeout/)).toBeInTheDocument();
});

it('matches Windows runtime identifiers and semantic version precedence', () => {
  const windows = { ...device, platform: 'win-x64', agentVersion: '0.7.0-rc.2' };
  const windowsRelease = {
    ...release,
    artifacts: [{ ...release.artifacts[0], platform: 'windows' }],
  };
  expect(updateEligibility(windows, windowsRelease, [])).toBeNull();
  expect(updateEligibility(windows, { ...windowsRelease, version: '0.7.0-rc.10' }, [])).toBeNull();
  expect(updateEligibility(windows, { ...windowsRelease, version: '0.7.0-rc.1' }, [])).toMatch(
    /newer/,
  );
  expect(
    updateEligibility(
      { ...windows, agentVersion: '0.7.0' },
      { ...windowsRelease, version: '0.7.0-rc.10' },
      [],
    ),
  ).toMatch(/newer/);
});
