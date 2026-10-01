import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { LiveStreamTabs } from '../components/LiveStreamTabs';
import { SettingsPage } from './SettingsPage';

const initialSettings = {
  revision: 2,
  streams: [
    { id: 'stream-twitch', platform: 'Twitch', url: 'https://video.example/twitch' },
    { id: 'stream-youtube', platform: 'YouTube', url: '' },
  ],
};

function response(payload: unknown, status = 200) {
  return {
    ok: status >= 200 && status < 300,
    status,
    statusText: status === 409 ? 'Conflict' : '',
    json: async () => payload,
  };
}

function renderSettings() {
  const queryClient = new QueryClient({
    defaultOptions: {
      queries: { retry: false, refetchOnWindowFocus: false },
    },
  });

  return render(
    <QueryClientProvider client={queryClient}>
      <SettingsPage csrfToken="csrf-fixture-token" />
    </QueryClientProvider>,
  );
}

function putRequest(fetchMock: ReturnType<typeof vi.fn>): RequestInit {
  const call = fetchMock.mock.calls.find(([input, init]) => {
    return String(input) === '/api/settings/streams' && (init?.method ?? 'GET') === 'PUT';
  });
  expect(call).toBeDefined();
  return call?.[1] as RequestInit;
}

describe('SettingsPage livestream configuration', () => {
  beforeEach(() => {
    vi.unstubAllGlobals();
  });

  afterEach(() => {
    vi.restoreAllMocks();
    vi.unstubAllGlobals();
  });

  it('reorders entries and saves arbitrary labels, blank URLs, revision and CSRF', async () => {
    const fetchMock = vi.fn().mockImplementation((input: string, init?: RequestInit) => {
      if (input === '/api/settings/streams' && (init?.method ?? 'GET') === 'PUT') {
        return Promise.resolve(
          response({
            revision: 3,
            streams: [
              { id: 'stream-youtube', platform: 'YouTube', url: '' },
              { id: 'stream-twitch', platform: 'Twitch', url: 'https://video.example/twitch' },
            ],
          }),
        );
      }

      return Promise.resolve(response(initialSettings));
    });
    vi.stubGlobal('fetch', fetchMock);

    const user = userEvent.setup();
    renderSettings();

    expect(await screen.findByRole('heading', { name: 'Livestream tabs' })).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Move stream 2 up' }));
    await user.click(screen.getByRole('button', { name: 'Save settings' }));

    expect(await screen.findByText('Livestream settings saved.')).toBeInTheDocument();
    const options = putRequest(fetchMock);
    expect(options.credentials).toBe('same-origin');
    expect((options.headers as Record<string, string>)['X-CSRF-Token']).toBe('csrf-fixture-token');
    expect(JSON.parse(String(options.body))).toEqual({
      expectedRevision: 2,
      streams: [
        { id: 'stream-youtube', platform: 'YouTube', url: '' },
        { id: 'stream-twitch', platform: 'Twitch', url: 'https://video.example/twitch' },
      ],
    });
    expect(screen.getByText('Revision 3')).toBeInTheDocument();
  });

  it('adds and removes rows while rejecting unsafe HTTPS URLs with credentials', async () => {
    const fetchMock = vi.fn().mockResolvedValue(response({ revision: 0, streams: [] }));
    vi.stubGlobal('fetch', fetchMock);

    const user = userEvent.setup();
    renderSettings();

    await screen.findByText('No livestreams configured. Add one when you are ready.');
    await user.click(screen.getByRole('button', { name: 'Add livestream' }));
    await user.type(screen.getByLabelText('Platform label'), 'My platform');
    await user.type(
      screen.getByLabelText('HTTPS embed URL'),
      'https://user:password@video.example/embed',
    );
    await user.click(screen.getByRole('button', { name: 'Save settings' }));

    expect(await screen.findByRole('alert')).toHaveTextContent('needs an HTTPS embed URL');
    expect(fetchMock.mock.calls.some(([, init]) => init?.method === 'PUT')).toBe(false);

    await user.click(screen.getByRole('button', { name: 'Remove' }));
    await waitFor(() =>
      expect(
        screen.getByText('No livestreams configured. Add one when you are ready.'),
      ).toBeInTheDocument(),
    );
  });

  it('updates the viewer immediately after saving and hides it when the URL is cleared', async () => {
    let serverSettings = { revision: 0, streams: [] as typeof initialSettings.streams };
    const fetchMock = vi.fn().mockImplementation((_input: string, init?: RequestInit) => {
      if (init?.method === 'PUT') {
        const request = JSON.parse(String(init.body)) as {
          expectedRevision: number;
          streams: typeof initialSettings.streams;
        };
        serverSettings = { revision: request.expectedRevision + 1, streams: request.streams };
      }

      return Promise.resolve(response(serverSettings));
    });
    vi.stubGlobal('fetch', fetchMock);

    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    const user = userEvent.setup();
    render(
      <QueryClientProvider client={queryClient}>
        <LiveStreamTabs />
        <SettingsPage csrfToken="csrf-fixture-token" />
      </QueryClientProvider>,
    );

    await screen.findByText('No livestreams configured. Add one when you are ready.');
    expect(screen.queryByRole('tablist')).not.toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Add livestream' }));
    await user.type(screen.getByLabelText('Platform label'), 'Example TV');
    await user.type(screen.getByLabelText('HTTPS embed URL'), 'https://video.example/live');
    await user.click(screen.getByRole('button', { name: 'Save settings' }));

    expect(await screen.findByRole('tab', { name: 'Example TV' })).toBeInTheDocument();
    expect(screen.getByTitle('Example TV live stream')).toHaveAttribute(
      'src',
      'https://video.example/live',
    );

    await user.clear(screen.getByLabelText('HTTPS embed URL'));
    await user.click(screen.getByRole('button', { name: 'Save settings' }));
    await waitFor(() => expect(screen.queryByRole('tablist')).not.toBeInTheDocument());
  });
});
