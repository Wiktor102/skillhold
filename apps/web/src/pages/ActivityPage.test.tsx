import { cleanup, render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { MemoryRouter } from 'react-router-dom';
import { afterEach, expect, it, vi } from 'vitest';
import { ActivityPage } from './ActivityPage';

afterEach(() => {
  cleanup();
  vi.unstubAllGlobals();
});

it('refreshes metadata-only local activity with owning-device links and revision details', async () => {
  let saved = false;
  const fetchMock = vi.fn(async (url: string) => {
    const data = url.startsWith('/api/activity/local')
      ? {
          activities: saved
            ? [
                {
                  eventId: 'local-event',
                  operationId: 'op',
                  sourceDeviceId: 'device',
                  skillId: 'local',
                  revisionId: 'local-revision',
                  committedAt: '2026-10-04T12:00:00Z',
                },
              ]
            : [],
        }
      : url.startsWith('/api/library/changes')
        ? { changes: [] }
        : url === '/api/library/skills'
          ? { skills: [] }
          : url === '/api/devices'
            ? { devices: [{ deviceId: 'device', name: 'Fixture laptop', state: 'online' }] }
            : {
                desired: [],
                observed: [],
                localSkills: [{ skillId: 'local', name: 'Local notes' }],
              };
    return new Response(JSON.stringify(data));
  });
  vi.stubGlobal('fetch', fetchMock);
  render(
    <QueryClientProvider
      client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}
    >
      <MemoryRouter>
        <ActivityPage csrfToken="csrf" />
      </MemoryRouter>
    </QueryClientProvider>,
  );
  expect(await screen.findByText(/No changes yet/)).toBeInTheDocument();
  saved = true;
  await userEvent.click(screen.getByRole('button', { name: 'Refresh' }));
  const link = await screen.findByRole('link', { name: 'Local notes' });
  expect(link).toHaveAttribute('href', '/devices/device/local/local');
  expect(screen.getByText('Local edit')).toBeInTheDocument();
  expect(screen.getByText('local-revision')).toBeInTheDocument();
  await waitFor(() =>
    expect(
      fetchMock.mock.calls.filter(([url]) => url.startsWith('/api/activity/local')),
    ).toHaveLength(2),
  );
  expect(fetchMock.mock.calls.some(([url]) => url.includes('local-commands'))).toBe(false);
});
