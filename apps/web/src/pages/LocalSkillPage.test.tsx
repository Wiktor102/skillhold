import { cleanup, render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { afterEach, expect, it, vi } from 'vitest';
import { LocalSkillPage } from './LocalSkillPage';
vi.mock('../components/SkillFilesEditor', () => ({
  SkillFilesEditor: () => <div>Local editor</div>,
}));
afterEach(() => {
  cleanup();
  vi.unstubAllGlobals();
});
const owner = {
  deviceId: 'device',
  name: 'Personal laptop',
  state: 'online',
  revokedAt: null,
  platform: 'Linux',
  agentVersion: '1',
  negotiatedProtocol: 1,
  capabilities: [],
  createdAt: new Date().toISOString(),
  lastSeenAt: new Date().toISOString(),
};
it('only reads local bytes after an explicit action and rejects failed relay outcomes', async () => {
  const commands: unknown[] = [];
  vi.stubGlobal(
    'fetch',
    vi.fn(async (url: string, init?: RequestInit) => {
      if (url === '/api/devices')
        return new Response(JSON.stringify({ devices: [owner], pairings: [] }));
      if (init?.method === 'POST') {
        commands.push(JSON.parse(String(init.body)));
        return new Response(
          JSON.stringify({ status: 'failed', errorCode: 'local_command_failed' }),
        );
      }
      return new Response(
        JSON.stringify({
          targets: [],
          desired: [],
          observed: [],
          localSkills: [
            {
              skillId: 'skill',
              name: 'Local notes',
              revisionId: 'local-revision',
              kind: 'managed',
              status: 'available',
            },
          ],
          lastReportedAt: new Date().toISOString(),
        }),
      );
    }),
  );
  render(
    <QueryClientProvider
      client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}
    >
      <MemoryRouter initialEntries={['/devices/device/local/skill']}>
        <Routes>
          <Route
            path="/devices/:deviceId/local/:skillId"
            element={<LocalSkillPage csrfToken="csrf" />}
          />
        </Routes>
      </MemoryRouter>
    </QueryClientProvider>,
  );
  const read = await screen.findByRole('button', { name: 'Read / edit on owning device' });
  expect(await screen.findByText(/Owned by Personal laptop/)).toBeInTheDocument();
  expect(commands).toHaveLength(0);
  await userEvent.click(read);
  expect(await screen.findByRole('alert')).toHaveTextContent('local_command_failed');
  expect(screen.queryByText('Local editor')).not.toBeInTheDocument();
  expect(commands[0]).toMatchObject({
    action: 'read',
    skillId: 'skill',
    expectedRevisionId: 'local-revision',
  });
});

it('blocks local actions on a revoked owning device even with recent inventory', async () => {
  vi.stubGlobal(
    'fetch',
    vi.fn(
      async (url: string) =>
        new Response(
          JSON.stringify(
            url === '/api/devices'
              ? {
                  devices: [{ ...owner, revokedAt: new Date().toISOString(), state: 'revoked' }],
                  pairings: [],
                }
              : {
                  targets: [],
                  desired: [],
                  observed: [],
                  localSkills: [
                    {
                      skillId: 'skill',
                      name: 'Local notes',
                      revisionId: 'revision',
                      kind: 'managed',
                      status: 'available',
                    },
                  ],
                  lastReportedAt: new Date().toISOString(),
                },
          ),
        ),
    ),
  );
  render(
    <QueryClientProvider client={new QueryClient()}>
      <MemoryRouter initialEntries={['/devices/device/local/skill']}>
        <Routes>
          <Route
            path="/devices/:deviceId/local/:skillId"
            element={<LocalSkillPage csrfToken="csrf" />}
          />
        </Routes>
      </MemoryRouter>
    </QueryClientProvider>,
  );
  expect(
    await screen.findByRole('button', { name: 'Read / edit on owning device' }),
  ).toBeDisabled();
  expect(screen.getByRole('button', { name: 'Promote to shared library' })).toBeDisabled();
  expect(
    await screen.findByText('This device is revoked. Local actions are unavailable.'),
  ).toBeInTheDocument();
});
it('keeps imported metadata visible before the next report without caching content', async () => {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  vi.stubGlobal(
    'fetch',
    vi.fn(async (url: string, init?: RequestInit) => {
      if (url === '/api/devices')
        return new Response(JSON.stringify({ devices: [owner], pairings: [] }));
      if (init?.method === 'POST')
        return new Response(
          JSON.stringify({
            status: 'ok',
            skillId: 'imported',
            name: 'Imported notes',
            revisionId: 'import-revision',
            files: null,
          }),
        );
      return new Response(
        JSON.stringify({
          targets: [],
          desired: [],
          observed: [],
          localSkills: [
            {
              skillId: 'original',
              name: 'Original notes',
              revisionId: 'original-revision',
              kind: 'unmanaged',
              status: 'available',
            },
          ],
          lastReportedAt: new Date().toISOString(),
        }),
      );
    }),
  );
  render(
    <QueryClientProvider client={client}>
      <MemoryRouter initialEntries={['/devices/device/local/original']}>
        <Routes>
          <Route
            path="/devices/:deviceId/local/:skillId"
            element={<LocalSkillPage csrfToken="csrf" />}
          />
        </Routes>
      </MemoryRouter>
    </QueryClientProvider>,
  );
  await userEvent.click(
    await screen.findByRole('button', { name: 'Import original into managed local skills' }),
  );
  expect(await screen.findByRole('heading', { name: 'Imported notes' })).toBeInTheDocument();
  expect(
    await screen.findByText(/Imported on the owning device. Awaiting inventory report./),
  ).toBeInTheDocument();
  expect(screen.getByRole('button', { name: 'Read / edit on owning device' })).toBeEnabled();
  expect(
    screen.queryByText('This skill is absent from the device inventory.'),
  ).not.toBeInTheDocument();
  expect(JSON.stringify(client.getQueryData(['deployment', 'device']))).not.toContain('files');
  expect(JSON.stringify(client.getQueryData(['deployment', 'device']))).not.toContain(
    'contentBase64',
  );
});
