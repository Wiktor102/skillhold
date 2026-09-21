import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter } from 'react-router-dom';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { AppRoutes } from './App';

const bootstrapResponse = {
  serverVersion: '0.1.0-dev',
  protocol: { minimum: 1, maximum: 3, preferred: 2 },
  capabilities: ['library.read', 'bootstrap.read'],
};

function renderRoute(initialEntry = '/') {
  const queryClient = new QueryClient({
    defaultOptions: {
      queries: { retry: false, refetchOnWindowFocus: false },
    },
  });

  return render(
    <QueryClientProvider client={queryClient}>
      <MemoryRouter initialEntries={[initialEntry]}>
        <AppRoutes />
      </MemoryRouter>
    </QueryClientProvider>,
  );
}

describe('web shell routes', () => {
  beforeEach(() => {
    vi.unstubAllGlobals();
  });

  afterEach(() => {
    vi.restoreAllMocks();
    vi.unstubAllGlobals();
  });

  it('renders live bootstrap data after the request leaves the loading state', async () => {
    const fetchMock = vi.fn().mockResolvedValue({
      ok: true,
      json: async () => bootstrapResponse,
    });
    vi.stubGlobal('fetch', fetchMock);

    renderRoute();

    expect(screen.getByText('Checking server bootstrap')).toBeInTheDocument();
    expect(await screen.findByText('Bootstrap response received')).toBeInTheDocument();
    expect(screen.getByText('0.1.0-dev')).toBeInTheDocument();
    expect(screen.getByText('1 to 3')).toBeInTheDocument();
    expect(screen.getByText('library.read')).toBeInTheDocument();
    expect(fetchMock).toHaveBeenCalledWith(
      '/api/bootstrap',
      expect.objectContaining({ headers: { Accept: 'application/json' } }),
    );
  });

  it('explains a failed bootstrap request and retries the real endpoint', async () => {
    const fetchMock = vi
      .fn()
      .mockResolvedValueOnce({ ok: false, status: 503, statusText: 'Service Unavailable' })
      .mockResolvedValueOnce({ ok: true, json: async () => bootstrapResponse });
    vi.stubGlobal('fetch', fetchMock);

    const user = userEvent.setup();
    renderRoute();

    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('Bootstrap unavailable');
    expect(alert).toHaveTextContent('HTTP 503');
    expect(alert).toHaveTextContent('Confirm the server URL and try again.');

    await user.click(screen.getByRole('button', { name: 'Try again' }));

    expect(await screen.findByText('Bootstrap response received')).toBeInTheDocument();
    expect(fetchMock).toHaveBeenCalledTimes(2);
  });

  it('keeps unavailable routes honest instead of rendering fake integrations', async () => {
    vi.stubGlobal(
      'fetch',
      vi.fn().mockResolvedValue({ ok: true, json: async () => bootstrapResponse }),
    );
    const user = userEvent.setup();
    renderRoute();

    await user.click(screen.getByRole('link', { name: 'Devices' }));

    expect(screen.getByRole('heading', { name: 'Devices' })).toBeInTheDocument();
    expect(screen.getByText('Unavailable in this phase.')).toBeInTheDocument();
    expect(
      screen.getByText(/There is no placeholder data or simulated integration/),
    ).toBeInTheDocument();
  });

  it('rejects a response that does not match the bootstrap contract', async () => {
    const fetchMock = vi.fn().mockResolvedValue({
      ok: true,
      json: async () => ({ serverVersion: '0.1.0-dev', capabilities: [] }),
    });
    vi.stubGlobal('fetch', fetchMock);

    renderRoute();

    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('invalid bootstrap response');
  });
});
