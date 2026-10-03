import { cleanup, render, screen } from '@testing-library/react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { afterEach, expect, it, vi } from 'vitest';
import { DevicesPage } from './DevicesPage';
vi.mock('../components/DeviceDeployments', () => ({ DeviceDeployments: () => null }));
afterEach(() => {
  cleanup();
  vi.unstubAllGlobals();
});
it('shows an old online heartbeat as offline and preserves revoked status', async () => {
  const base = {
    deviceId: 'device',
    name: 'Laptop',
    state: 'online',
    revokedAt: null,
    platform: 'Linux',
    agentVersion: '1',
    negotiatedProtocol: 1,
    capabilities: [],
    createdAt: new Date().toISOString(),
    lastSeenAt: new Date(Date.now() - 91_000).toISOString(),
  };
  vi.stubGlobal(
    'fetch',
    vi.fn(
      async () =>
        new Response(
          JSON.stringify({
            devices: [
              base,
              {
                ...base,
                deviceId: 'revoked',
                name: 'Retired',
                revokedAt: new Date().toISOString(),
                lastSeenAt: new Date().toISOString(),
              },
            ],
            pairings: [],
          }),
        ),
    ),
  );
  render(
    <QueryClientProvider client={new QueryClient()}>
      <DevicesPage csrfToken="csrf" />
    </QueryClientProvider>,
  );
  expect(await screen.findByText('Offline')).toBeInTheDocument();
  expect(screen.getAllByText('Revoked').length).toBeGreaterThan(0);
});
