import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { LiveStreamTabs } from './LiveStreamTabs';

function response(payload: unknown, status = 200) {
  return {
    ok: status >= 200 && status < 300,
    status,
    statusText: '',
    json: async () => payload,
  };
}

function renderTabs() {
  const queryClient = new QueryClient({
    defaultOptions: {
      queries: { retry: false, refetchOnWindowFocus: false },
    },
  });

  return render(
    <QueryClientProvider client={queryClient}>
      <LiveStreamTabs />
    </QueryClientProvider>,
  );
}

describe('LiveStreamTabs', () => {
  beforeEach(() => {
    vi.unstubAllGlobals();
  });

  afterEach(() => {
    vi.restoreAllMocks();
    vi.unstubAllGlobals();
  });

  it('renders only usable HTTPS streams with keyboard-accessible tabs and a sandboxed iframe', async () => {
    const fetchMock = vi.fn().mockResolvedValue(
      response({
        revision: 4,
        streams: [
          { id: 'stream-twitch', platform: 'Twitch', url: 'https://video.example/twitch' },
          { id: 'stream-hidden', platform: 'Hidden', url: '   ' },
          { id: 'stream-http', platform: 'Unsafe', url: 'http://video.example/unsafe' },
          { id: 'stream-kick', platform: 'Kick', url: 'https://video.example/kick' },
        ],
      }),
    );
    vi.stubGlobal('fetch', fetchMock);

    const user = userEvent.setup();
    renderTabs();

    expect(await screen.findByRole('heading', { name: 'Live streams' })).toBeInTheDocument();
    expect(screen.getAllByRole('tab')).toHaveLength(2);
    expect(screen.getByRole('tab', { name: 'Twitch' })).toHaveAttribute('aria-selected', 'true');
    expect(screen.getByRole('tab', { name: 'Twitch' })).toHaveAttribute(
      'aria-controls',
      screen.getByRole('tab', { name: 'Kick' }).getAttribute('aria-controls'),
    );
    expect(
      document.getElementById(
        screen.getByRole('tab', { name: 'Kick' }).getAttribute('aria-controls') ?? '',
      ),
    ).toBeInTheDocument();

    const iframe = screen.getByTitle('Twitch live stream');
    expect(iframe).toHaveAttribute('src', 'https://video.example/twitch');
    expect(iframe).toHaveAttribute('loading', 'lazy');
    expect(iframe).toHaveAttribute('referrerpolicy', 'no-referrer');
    expect(iframe).toHaveAttribute('sandbox', 'allow-scripts allow-same-origin');
    expect(iframe).toHaveAttribute('allow', 'autoplay; fullscreen; picture-in-picture');

    await user.click(screen.getByRole('tab', { name: 'Kick' }));
    expect(screen.getByTitle('Kick live stream')).toBeInTheDocument();
    expect(screen.getByRole('tab', { name: 'Kick' })).toHaveAttribute('aria-selected', 'true');
    expect(screen.getByRole('tab', { name: 'Kick' })).toHaveAttribute('tabindex', '0');

    await user.keyboard('{ArrowLeft}');
    expect(screen.getByTitle('Twitch live stream')).toBeInTheDocument();
    expect(screen.getByRole('tab', { name: 'Twitch' })).toHaveFocus();
  });

  it('stays hidden when the server has no nonempty HTTPS URL', async () => {
    const fetchMock = vi.fn().mockResolvedValue(
      response({
        revision: 0,
        streams: [{ id: 'stream-blank', platform: 'Twitch', url: '' }],
      }),
    );
    vi.stubGlobal('fetch', fetchMock);

    renderTabs();

    await waitFor(() =>
      expect(fetchMock).toHaveBeenCalledWith(
        '/api/settings/streams',
        expect.objectContaining({ credentials: 'same-origin' }),
      ),
    );
    expect(screen.queryByRole('tablist')).not.toBeInTheDocument();
  });
});
