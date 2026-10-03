import { cleanup, render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { MemoryRouter } from 'react-router-dom';
import { afterEach, expect, it, vi } from 'vitest';
import { DeviceDeployments } from './DeviceDeployments';
afterEach(() => {
  cleanup();
  vi.unstubAllGlobals();
});
it('shows independent revisions, blocks unavailable targets and retries the same selection after a lost response', async () => {
  const writes: string[] = [];
  const fetchMock = vi.fn(async (url: string, init?: RequestInit) => {
    if (init?.method === 'POST') {
      writes.push(String(init.body));
      throw new TypeError('connection lost');
    }
    const response = url.includes('/api/library')
      ? {
          skills: [
            { skillId: 'skill', name: 'Useful skill', revisionId: 'canonical', isDeleted: false },
          ],
        }
      : {
          targets: [
            {
              targetId: 'codex',
              availability: 'available',
              deploymentRoot: '/fixture/codex',
              discoveryRoots: ['/fixture/codex'],
              reloadVerified: false,
              coupledTargetIds: [],
              constraint: null,
            },
            {
              targetId: 'cursor',
              availability: 'unavailable',
              deploymentRoot: '/fixture/cursor',
              discoveryRoots: ['/fixture/cursor'],
              reloadVerified: false,
              coupledTargetIds: [],
              constraint: null,
            },
          ],
          localSkills: [],
          desired: [
            {
              targetId: 'codex',
              skillId: 'skill',
              enabled: false,
              operationId: 'previous',
              mode: 'auto',
            },
          ],
          observed: [
            {
              targetId: 'codex',
              skillId: 'skill',
              localRevisionId: 'local-revision',
              appliedRevisionId: 'applied-revision',
              status: 'conflict',
              errorCode: 'dirty_copy',
            },
          ],
          lastReportedAt: new Date().toISOString(),
        };
    return new Response(JSON.stringify(response));
  });
  vi.stubGlobal('fetch', fetchMock);
  render(
    <QueryClientProvider
      client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}
    >
      <MemoryRouter>
        <DeviceDeployments deviceId="device" csrfToken="csrf" revoked={false} />
      </MemoryRouter>
    </QueryClientProvider>,
  );
  const checkboxes = await screen.findAllByRole('checkbox');
  expect(checkboxes[1]).toBeDisabled();
  expect(screen.getByTitle('local-revision').closest('small')).toHaveTextContent('dirty_copy');
  await userEvent.click(checkboxes[0]!);
  await userEvent.click(await screen.findByRole('button', { name: 'Retry selection' }));
  await waitFor(() => expect(writes).toHaveLength(2));
  expect(writes[1]).toBe(writes[0]);
  expect(JSON.parse(writes[0]!)).toMatchObject({
    enabled: true,
    expectedOperationId: 'previous',
    scope: 'shared',
  });
});
