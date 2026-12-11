import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { createMemoryRouter, RouterProvider } from 'react-router-dom';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

vi.hoisted(() => {
  vi.stubEnv('DEV', false);
  vi.stubEnv('VITE_DEMO_MODE', 'false');
  vi.stubEnv('VITE_AZURE_AD_TENANT_ID', 'synthetic-tenant');
  vi.stubEnv('VITE_AZURE_AD_CLIENT_ID', 'synthetic-client');
  vi.stubEnv('VITE_AZURE_AD_SCOPE', 'api://synthetic-client/access_as_user');
});

const { apiGet } = vi.hoisted(() => ({ apiGet: vi.fn() }));

vi.mock('../../../lib/axios', () => ({
  apiClient: { get: apiGet, post: vi.fn() },
}));

vi.mock('../../../providers/useAuth', () => ({
  useAuth: () => ({
    hasAuthToken: false,
    isAuthenticated: false,
    isLoading: false,
    user: null,
    establishSession: vi.fn(),
  }),
}));

const enabledConfiguration = {
  enabled: true,
  clientId: 'a5400000-0000-4000-8000-0000000000c1',
  authorizationEndpoint: 'https://authy.example.test/authorize',
  redirectUri: 'https://app.example.test/auth/callback',
};

async function renderLogin(path = '/login') {
  const { Login } = await import('./Login');
  const router = createMemoryRouter([{ path: '/login', element: <Login /> }], { initialEntries: [path] });
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={client}>
      <RouterProvider router={router} />
    </QueryClientProvider>,
  );
}

const assign = vi.fn();
const originalLocation = window.location;

const setLocation = (search: string) => {
  Object.defineProperty(window, 'location', {
    configurable: true,
    value: { ...originalLocation, pathname: '/login', search, hash: '', assign },
  });
};

beforeEach(() => {
  sessionStorage.clear();
  apiGet.mockReset();
  assign.mockReset();
  setLocation('');
});

afterEach(() => {
  cleanup();
  Object.defineProperty(window, 'location', { configurable: true, value: originalLocation });
  vi.restoreAllMocks();
});

describe('Log ind med Authy', () => {
  it('stays hidden when Authy is not configured, keeping Microsoft and one-time code', async () => {
    apiGet.mockResolvedValue({ enabled: false, clientId: null, authorizationEndpoint: null, redirectUri: null });

    await renderLogin();

    await waitFor(() => expect(apiGet).toHaveBeenCalledWith('/api/auth/authy/config', expect.anything()));
    expect(document.getElementById('login-microsoft')).toBeInTheDocument();
    expect(document.getElementById('login-otc')).toBeInTheDocument();
    expect(document.getElementById('login-authy')).not.toBeInTheDocument();
  });

  it('stays hidden when the configuration cannot be read', async () => {
    apiGet.mockRejectedValue(new Error('offline'));

    await renderLogin();

    await waitFor(() => expect(apiGet).toHaveBeenCalled());
    expect(document.getElementById('login-microsoft')).toBeInTheDocument();
    expect(document.getElementById('login-authy')).not.toBeInTheDocument();
  });

  it('is offered next to the Microsoft and one-time-code logins when configured', async () => {
    apiGet.mockResolvedValue(enabledConfiguration);

    await renderLogin();

    const authy = await screen.findByRole('button', { name: 'Log ind med Authy' });
    expect(authy).toHaveAttribute('id', 'login-authy');
    expect(document.getElementById('login-microsoft')).toBeInTheDocument();
    expect(document.getElementById('login-otc')).toBeInTheDocument();
  });

  it('starts Authorization Code with PKCE S256 and a stored state', async () => {
    apiGet.mockResolvedValue(enabledConfiguration);
    setLocation('?returnTo=%2Fapp%2Ftimer');
    await renderLogin('/login?returnTo=%2Fapp%2Ftimer');

    fireEvent.click(await screen.findByRole('button', { name: 'Log ind med Authy' }));

    await waitFor(() => expect(assign).toHaveBeenCalledTimes(1));
    const authorize = new URL(assign.mock.calls[0][0] as string);
    expect(`${authorize.origin}${authorize.pathname}`).toBe('https://authy.example.test/authorize');
    expect(authorize.searchParams.get('response_type')).toBe('code');
    expect(authorize.searchParams.get('client_id')).toBe(enabledConfiguration.clientId);
    expect(authorize.searchParams.get('redirect_uri')).toBe(enabledConfiguration.redirectUri);
    expect(authorize.searchParams.get('code_challenge_method')).toBe('S256');
    expect(authorize.searchParams.get('code_challenge')).toMatch(/^[A-Za-z0-9_-]{43}$/);
    const stored = JSON.parse(sessionStorage.getItem('workslip.authyLoginPkce') ?? '{}') as Record<string, unknown>;
    expect(stored.state).toBe(authorize.searchParams.get('state'));
    expect(stored.returnTo).toBe('/app/timer');
    expect(String(stored.codeVerifier)).not.toBe(authorize.searchParams.get('code_challenge'));
  });
});
