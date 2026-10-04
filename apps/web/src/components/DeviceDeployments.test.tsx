import { act, cleanup, render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { MemoryRouter } from 'react-router-dom';
import { afterEach, expect, it, vi } from 'vitest';
import { DeviceDeployments } from './DeviceDeployments';
import type { DeploymentRequest } from '../api/deployments';
afterEach(() => {
  cleanup();
  vi.unstubAllGlobals();
});

function selectionFixture() {
  return {
    targets: [
      {
        targetId: 'codex',
        availability: 'available',
        deploymentRoot: '/fixture/codex',
        discoveryRoots: [],
        reloadVerified: false,
        coupledTargetIds: [],
        constraint: null,
      },
    ],
    localSkills: [],
    desired: [
      {
        targetId: 'codex',
        skillId: 'fixture-skill',
        scope: 'shared',
        enabled: false,
        operationId: 'previous-operation',
        mode: 'auto',
      },
    ],
    observed: [],
    lastReportedAt: new Date().toISOString(),
  };
}

function libraryResponse() {
  return Response.json({
    skills: [
      {
        skillId: 'fixture-skill',
        name: 'Fixture skill',
        revisionId: 'fixture-revision',
        isDeleted: false,
      },
    ],
  });
}

function renderSelections() {
  render(
    <QueryClientProvider
      client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}
    >
      <MemoryRouter>
        <DeviceDeployments deviceId="fixture-device" csrfToken="synthetic-csrf" revoked={false} />
      </MemoryRouter>
    </QueryClientProvider>,
  );
}

it('keeps a second toggle disabled until refreshed inventory supplies the accepted operation', async () => {
  const state = selectionFixture();
  const writes: DeploymentRequest[] = [];
  let reads = 0;
  let releaseRefresh!: (response: Response) => void;
  const deferredRefresh = new Promise<Response>((resolve) => {
    releaseRefresh = resolve;
  });
  vi.stubGlobal(
    'fetch',
    vi.fn(async (url: string, init?: RequestInit) => {
      if (init?.method === 'POST') {
        const request: DeploymentRequest = JSON.parse(String(init.body));
        writes.push(request);
        if (request.expectedOperationId !== state.desired[0]!.operationId)
          return Response.json({ detail: 'selection_changed' }, { status: 409 });
        state.desired[0] = { ...state.desired[0]!, ...request };
        return Response.json(state.desired[0]);
      }
      if (url.includes('/api/library')) return libraryResponse();
      reads++;
      if (reads === 2) return deferredRefresh;
      return Response.json(state);
    }),
  );
  renderSelections();
  const checkbox = await screen.findByRole('checkbox');
  await userEvent.click(checkbox);
  await waitFor(() => expect(reads).toBe(2));
  // Flush mutation notifications while the inventory response remains withheld.
  await act(async () => {
    await new Promise((resolve) => setTimeout(resolve, 30));
  });
  expect(checkbox).toBeDisabled();
  await userEvent.click(checkbox);
  expect(writes).toHaveLength(1);
  const acceptedOperation = writes[0]!.operationId;
  await act(async () => releaseRefresh(Response.json(state)));
  await waitFor(() => expect(checkbox).toBeEnabled());
  expect(checkbox).toBeChecked();
  await userEvent.click(checkbox);
  await waitFor(() => expect(writes).toHaveLength(2));
  expect(writes[1]).toMatchObject({
    expectedOperationId: acceptedOperation,
    enabled: false,
  });
  expect(writes[1]!.operationId).not.toBe(acceptedOperation);
  await waitFor(() => expect(checkbox).toBeEnabled());
  expect(checkbox).not.toBeChecked();
  expect(screen.queryByRole('alert')).not.toBeInTheDocument();
});

it('preserves a rejected concurrent selection request until an explicit reload', async () => {
  const state = selectionFixture();
  const writes: DeploymentRequest[] = [];
  vi.stubGlobal(
    'fetch',
    vi.fn(async (url: string, init?: RequestInit) => {
      if (init?.method === 'POST') {
        const request: DeploymentRequest = JSON.parse(String(init.body));
        writes.push(request);
        if (request.expectedOperationId !== state.desired[0]!.operationId)
          return Response.json({ detail: 'selection_changed' }, { status: 409 });
        state.desired[0] = { ...state.desired[0]!, ...request };
        return Response.json(state.desired[0]);
      }
      if (url.includes('/api/library')) return libraryResponse();
      return Response.json(state);
    }),
  );
  renderSelections();
  const checkbox = await screen.findByRole('checkbox');
  // Another owner session changes the selection after this inventory was read.
  state.desired[0] = { ...state.desired[0]!, enabled: true, operationId: 'concurrent-operation' };
  await userEvent.click(checkbox);
  expect(await screen.findByRole('alert')).toHaveTextContent('HTTP 409');
  expect(checkbox).toBeDisabled();
  await userEvent.click(screen.getByRole('button', { name: 'Retry selection' }));
  await waitFor(() => expect(writes).toHaveLength(2));
  expect(writes[1]).toEqual(writes[0]);
  expect(writes[1]!.expectedOperationId).toBe('previous-operation');
  expect(state.desired[0]!.operationId).toBe('concurrent-operation');
  await screen.findByRole('button', { name: 'Reload selection' });
  await userEvent.click(screen.getByRole('button', { name: 'Reload selection' }));
  await waitFor(() => expect(checkbox).toBeChecked());
  await waitFor(() => expect(checkbox).toBeEnabled());
  await userEvent.click(checkbox);
  await waitFor(() => expect(writes).toHaveLength(3));
  expect(writes[2]).toMatchObject({ expectedOperationId: 'concurrent-operation', enabled: false });
  expect(writes[2]!.operationId).not.toBe(writes[0]!.operationId);
  await waitFor(() => expect(checkbox).toBeEnabled());
  expect(screen.queryByRole('alert')).not.toBeInTheDocument();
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
