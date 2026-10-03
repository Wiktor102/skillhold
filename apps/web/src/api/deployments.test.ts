import { afterEach, describe, expect, it, vi } from 'vitest';
import { deviceOnline, localCommand, setDeployment, type DeploymentState } from './deployments';
afterEach(() => vi.unstubAllGlobals());
describe('device deployment commands', () => {
  it('keeps the operation identity and expected selection for retry', async () => {
    const fetchMock = vi
      .fn()
      .mockImplementation(() =>
        Promise.resolve(new Response(JSON.stringify({ enabled: false }), { status: 200 })),
      );
    vi.stubGlobal('fetch', fetchMock);
    const request = {
      operationId: 'operation',
      expectedOperationId: 'previous',
      enabled: false,
      scope: 'shared',
      mode: 'auto',
    };
    await setDeployment('device', 'codex', 'skill', request, 'csrf');
    await setDeployment('device', 'codex', 'skill', request, 'csrf');
    expect(fetchMock.mock.calls[0]?.[1].body).toBe(JSON.stringify(request));
    expect(fetchMock.mock.calls[1]?.[1].body).toBe(JSON.stringify(request));
    expect(fetchMock.mock.calls[0]?.[1].headers['X-CSRF-Token']).toBe('csrf');
  });
  it.each(['failed', 'conflict'])(
    'does not treat a relay %s response as success',
    async (status) => {
      vi.stubGlobal(
        'fetch',
        vi.fn().mockResolvedValue(
          new Response(JSON.stringify({ status, errorCode: 'revision_changed' }), {
            status: 200,
          }),
        ),
      );
      await expect(
        localCommand(
          'device',
          { operationId: 'operation', skillId: 'skill', action: 'read' },
          'csrf',
        ),
      ).rejects.toThrow('revision_changed');
    },
  );
  it('requires a recent inventory heartbeat for local actions', () => {
    const state = {
      lastReportedAt: new Date(Date.now() - 91_000).toISOString(),
    } as DeploymentState;
    expect(deviceOnline(state)).toBe(false);
    expect(deviceOnline(undefined)).toBe(false);
    expect(deviceOnline({ ...state, lastReportedAt: new Date().toISOString() })).toBe(true);
  });
});
