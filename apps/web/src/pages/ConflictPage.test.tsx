import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { ConflictPage } from './ConflictPage';
import { fetchConflicts, fetchVariants, resolveConflict } from '../api/conflicts';
vi.mock('../api/conflicts', () => ({
  fetchConflicts: vi.fn(),
  fetchVariants: vi.fn(),
  resolveConflict: vi.fn(),
}));
afterEach(() => vi.clearAllMocks());
describe('conflict resolution recovery', () => {
  it('retries the same command after an unknown outcome and blocks alternative choices', async () => {
    vi.mocked(fetchConflicts).mockResolvedValue({
      conflicts: [
        {
          conflictId: 'synthetic-conflict',
          skillId: 'synthetic-skill',
          canonicalRevisionId: 'old',
          incomingRevisionId: 'incoming',
          expectedBaseRevisionId: 'old',
          status: 'open',
          createdAt: '2026-10-03T00:00:00Z',
        },
      ],
    });
    const snapshot = {
      skillId: 'synthetic-skill',
      revisionId: 'current',
      name: 'Synthetic skill',
      isTombstone: false,
      files: [],
    };
    vi.mocked(fetchVariants).mockResolvedValue({
      canonical: snapshot,
      incoming: { ...snapshot, revisionId: 'incoming' },
      files: [],
    });
    vi.mocked(resolveConflict)
      .mockRejectedValueOnce(new Error('Connection interrupted'))
      .mockResolvedValue({
        operationId: 'operation',
        skillId: 'synthetic-skill',
        revisionId: 'resolved',
        outcome: 'resolved',
      });
    const client = new QueryClient({
      defaultOptions: { queries: { retry: false }, mutations: { retry: false } },
    });
    render(
      <QueryClientProvider client={client}>
        <ConflictPage csrfToken="synthetic-csrf" />
      </QueryClientProvider>,
    );
    const user = userEvent.setup();
    await user.click(await screen.findByRole('button', { name: 'Keep canonical' }));
    await screen.findByText('Connection interrupted');
    expect(screen.getByRole('button', { name: 'Use incoming' })).toBeDisabled();
    await user.click(screen.getByRole('button', { name: 'Retry resolution' }));
    await waitFor(() => expect(resolveConflict).toHaveBeenCalledTimes(2));
    const calls = vi.mocked(resolveConflict).mock.calls;
    expect(calls[0][1]).toEqual(calls[1][1]);
    expect(calls[1][1]).toMatchObject({ resolution: 0, expectedBaseRevisionId: 'current' });
    client.clear();
  });
});
