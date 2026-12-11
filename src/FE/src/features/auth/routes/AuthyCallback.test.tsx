import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { createMemoryRouter, RouterProvider } from 'react-router-dom';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

const { apiPost, establishSession } = vi.hoisted(() => ({
  apiPost: vi.fn(),
  establishSession: vi.fn(),
}));

vi.mock('../../../lib/axios', () => ({
  apiClient: { get: vi.fn(), post: apiPost },
}));

vi.mock('../../../providers/useAuth', () => ({
  useAuth: () => ({
    hasAuthToken: false,
    isAuthenticated: false,
    isLoading: false,
    user: null,
    establishSession,
  }),
}));

const organizationA = { organizationId: 'a5400000-0000-4000-8000-0000000000b1', name: 'Alfa El' };
const organizationB = { organizationId: 'a5400000-0000-4000-8000-0000000000b2', name: 'Beta VVS' };

const session = (role: string) => ({
  token: 'workslip-session',
  tokenType: 'Bearer',
  expiresIn: 3600,
  user: { userId: 'u1', organizationId: organizationB.organizationId, email: 'person@example.test', displayName: 'Person', role },
});

const apiRefusal = (status: number, data: unknown) =>
  Object.assign(new Error(`HTTP ${status}`), { isAxiosError: true, response: { status, data } });

const storeAttempt = (state = 'state-1', returnTo = '/app') => {
  sessionStorage.setItem('workslip.authyLoginPkce', JSON.stringify({
    state,
    codeVerifier: 'v'.repeat(64),
    returnTo,
    createdAt: Date.now(),
  }));
};

async function renderCallback(search: string) {
  window.history.replaceState(null, '', `/auth/callback${search}`);
  const { AuthyCallback } = await import('./AuthyCallback');
  const router = createMemoryRouter([
    { path: '/auth/callback', element: <AuthyCallback /> },
    { path: '/login', element: <div id="login-page" /> },
    { path: '/app', element: <div id="app-home" /> },
    { path: '/app/timer', element: <div id="app-timer" /> },
    { path: '*', element: <div id="other-page" /> },
  ], { initialEntries: [`/auth/callback${search}`] });
  render(<RouterProvider router={router} />);
  return router;
}

beforeEach(() => {
  sessionStorage.clear();
  apiPost.mockReset();
  establishSession.mockReset();
});

afterEach(() => {
  cleanup();
  window.history.replaceState(null, '', '/');
});

describe('Authy callback', () => {
  it('goes straight in with one mapped organization and removes the code from the address', async () => {
    storeAttempt('state-1', '/app/timer');
    apiPost
      .mockResolvedValueOnce({ accessToken: 'authy-access', expiresIn: 900 })
      .mockResolvedValueOnce(session('User'));

    const router = await renderCallback('?code=code-1&state=state-1');

    await waitFor(() => expect(establishSession).toHaveBeenCalledWith('workslip-session', 'person@example.test', 'User'));
    expect(apiPost).toHaveBeenNthCalledWith(1, '/api/auth/authy/token', { code: 'code-1', codeVerifier: 'v'.repeat(64) }, expect.anything());
    expect(apiPost).toHaveBeenNthCalledWith(2, '/api/auth/authy-login', { accessToken: 'authy-access', organizationId: null }, expect.anything());
    expect(router.state.location.pathname).toBe('/app/timer');
    expect(window.location.search).toBe('');
    expect(sessionStorage.getItem('workslip.authyLoginPkce')).toBeNull();
  });

  it('shows a plain organization choice and signs in to the chosen one', async () => {
    storeAttempt();
    apiPost
      .mockResolvedValueOnce({ accessToken: 'authy-access', expiresIn: 900 })
      .mockRejectedValueOnce(apiRefusal(409, {
        error: 'authy_organization_choice_required',
        message: 'Vælg den virksomhed, du vil logge ind i.',
        organizations: [organizationA, organizationB],
      }))
      .mockResolvedValueOnce(session('Admin'));

    await renderCallback('?code=code-1&state=state-1');

    expect(await screen.findByRole('heading', { name: 'Vælg virksomhed' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Alfa El' })).toHaveAttribute('id', `authy-organization-${organizationA.organizationId}`);
    fireEvent.click(screen.getByRole('button', { name: 'Beta VVS' }));

    await waitFor(() => expect(establishSession).toHaveBeenCalledWith('workslip-session', 'person@example.test', 'Admin'));
    expect(apiPost).toHaveBeenLastCalledWith(
      '/api/auth/authy-login',
      { accessToken: 'authy-access', organizationId: organizationB.organizationId },
      expect.anything(),
    );
  });

  it('refuses a callback whose state does not match the started login, without calling the API', async () => {
    storeAttempt('state-1');

    await renderCallback('?code=code-1&state=forged');

    expect(await screen.findByRole('alert')).toHaveTextContent('Login med Authy udløb. Prøv igen.');
    expect(apiPost).not.toHaveBeenCalled();
    expect(document.getElementById('authy-callback-back')).toBeInTheDocument();
  });

  it('shows the refusal in plain words and offers the way back to login', async () => {
    storeAttempt();
    apiPost
      .mockResolvedValueOnce({ accessToken: 'authy-access', expiresIn: 900 })
      .mockRejectedValueOnce(apiRefusal(401, {
        error: 'authy_role_not_allowed',
        message: 'Din rolle i Authy giver ikke adgang til Workslip. Bed din administrator om rollen Administrator eller Medarbejder.',
        organizations: null,
      }));

    const router = await renderCallback('?code=code-1&state=state-1');

    expect(await screen.findByRole('alert')).toHaveTextContent('Din rolle i Authy giver ikke adgang til Workslip.');
    expect(establishSession).not.toHaveBeenCalled();
    fireEvent.click(screen.getByRole('button', { name: 'Tilbage til login' }));
    await waitFor(() => expect(router.state.location.pathname).toBe('/login'));
  });

  it('says Authy is unavailable when the API cannot be reached', async () => {
    storeAttempt();
    apiPost.mockRejectedValueOnce(Object.assign(new Error('Network Error'), { isAxiosError: true }));

    await renderCallback('?code=code-1&state=state-1');

    expect(await screen.findByRole('alert')).toHaveTextContent('Authy svarer ikke lige nu.');
  });

  it('sends a visit without callback parameters back to login', async () => {
    const router = await renderCallback('');

    await waitFor(() => expect(router.state.location.pathname).toBe('/login'));
    expect(apiPost).not.toHaveBeenCalled();
  });
});
