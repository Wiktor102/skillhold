import { afterEach, describe, expect, it, vi } from 'vitest';
import { resolveConflict } from './conflicts';
import { ApiRequestError } from './request';
afterEach(() => vi.unstubAllGlobals());
const request = {
  operationId: 'synthetic-operation',
  expectedBaseRevisionId: 'synthetic-revision',
  resolution: 0,
};
describe('conflict resolution', () => {
  it('keeps the operation and expected revision with CSRF protection', async () => {
    const fetch = vi
      .fn()
      .mockResolvedValue(new Response(JSON.stringify({ outcome: 'resolved' }), { status: 200 }));
    vi.stubGlobal('fetch', fetch);
    await resolveConflict('synthetic-conflict', request, 'synthetic-csrf');
    expect(fetch).toHaveBeenCalledWith(
      '/api/library/conflicts/synthetic-conflict/resolve',
      expect.objectContaining({
        credentials: 'same-origin',
        headers: expect.objectContaining({ 'X-CSRF-Token': 'synthetic-csrf' }),
        body: JSON.stringify(request),
      }),
    );
  });
  it('does not accept a stale response as a resolution', async () => {
    vi.stubGlobal(
      'fetch',
      vi
        .fn()
        .mockResolvedValue(new Response(JSON.stringify({ outcome: 'conflict' }), { status: 200 })),
    );
    await expect(resolveConflict('synthetic-conflict', request, 'synthetic-csrf')).rejects.toThrow(
      'Refresh variants',
    );
  });
  it('preserves expired-session status for the page handler', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue(new Response(null, { status: 401 })));
    await expect(
      resolveConflict('synthetic-conflict', request, 'synthetic-csrf'),
    ).rejects.toBeInstanceOf(ApiRequestError);
  });
});
