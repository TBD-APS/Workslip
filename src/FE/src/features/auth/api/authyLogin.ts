import { useQuery } from '@tanstack/react-query';
import { isAxiosError } from 'axios';
import { apiClient } from '../../../lib/axios';
import type {
  AuthTokenResponse,
  AuthyClientConfiguration,
  AuthyCodeExchangeResponse,
  AuthyLoginProblem,
  AuthyOrganizationChoice,
} from '../../../api/generated/models';
import { sanitizeReturnTo } from './entraLogin';
import { randomUrlSafe, sha256Base64Url } from './pkce';

const AUTHY_PKCE_KEY = 'workslip.authyLoginPkce';
// Authy keeps a sign-in request open for ten minutes; an older stored attempt is dead.
const AUTHY_PKCE_MAX_AGE_MS = 10 * 60 * 1000;

export const AUTHY_CALLBACK_PATH = '/auth/callback';

const GENERIC_FAILURE = 'Vi kunne ikke logge dig ind med Authy. Prøv igen.';
const UNAVAILABLE = 'Authy svarer ikke lige nu. Prøv igen om lidt, eller log ind med Microsoft.';
const EXPIRED = 'Login med Authy udløb. Prøv igen.';
const CANCELLED = 'Login med Authy blev afbrudt. Prøv igen, når du er klar.';

interface AuthyPkceState {
  state: string;
  codeVerifier: string;
  returnTo: string;
  createdAt: number;
}

/** A refusal the person can read. `code` is the API's stable error code. */
export class AuthyLoginError extends Error {
  public readonly code: string;

  constructor(code: string, message: string) {
    super(message);
    this.name = 'AuthyLoginError';
    this.code = code;
  }
}

export type AuthySignInResult =
  | { kind: 'signedIn'; auth: AuthTokenResponse }
  | { kind: 'chooseOrganization'; organizations: AuthyOrganizationChoice[]; message: string };

export const authyConfigurationQueryKey = ['auth', 'authy-configuration'] as const;

export const fetchAuthyConfiguration = async (): Promise<AuthyClientConfiguration> =>
  await apiClient.get('/api/auth/authy/config', {
    skipAuthRefresh: true,
    skipGlobalErrorToast: true,
  }) as unknown as AuthyClientConfiguration;

/**
 * Whether "Log ind med Authy" is offered. Any failure hides the button: the
 * Microsoft and one-time-code logins never depend on Authy.
 */
export const useAuthyLoginConfiguration = (enabled = true) =>
  useQuery({
    queryKey: authyConfigurationQueryKey,
    queryFn: fetchAuthyConfiguration,
    enabled,
    retry: false,
    staleTime: 5 * 60 * 1000,
  });

export const isAuthyConfigured = (configuration: AuthyClientConfiguration | undefined) =>
  Boolean(
    configuration?.enabled
    && configuration.clientId
    && configuration.authorizationEndpoint
    && configuration.redirectUri,
  );

export const startAuthyLogin = async (configuration: AuthyClientConfiguration, returnTo?: string | null) => {
  if (!isAuthyConfigured(configuration)) {
    throw new AuthyLoginError('authy_login_disabled', 'Log ind med Authy er ikke slået til.');
  }

  const codeVerifier = randomUrlSafe(64);
  const codeChallenge = await sha256Base64Url(codeVerifier);
  const state = randomUrlSafe(32);
  const pkce: AuthyPkceState = {
    state,
    codeVerifier,
    returnTo: sanitizeReturnTo(returnTo),
    createdAt: Date.now(),
  };
  sessionStorage.setItem(AUTHY_PKCE_KEY, JSON.stringify(pkce));

  const authorizeUrl = new URL(configuration.authorizationEndpoint!);
  authorizeUrl.searchParams.set('response_type', 'code');
  authorizeUrl.searchParams.set('client_id', configuration.clientId!);
  authorizeUrl.searchParams.set('redirect_uri', configuration.redirectUri!);
  authorizeUrl.searchParams.set('state', state);
  authorizeUrl.searchParams.set('code_challenge', codeChallenge);
  authorizeUrl.searchParams.set('code_challenge_method', 'S256');

  window.location.assign(authorizeUrl.toString());
};

export const clearAuthyLoginSession = () => {
  sessionStorage.removeItem(AUTHY_PKCE_KEY);
};

/**
 * Reads the Authy callback once: checks `state`, removes the code from the
 * address bar (so Back and reload never resend it) and exchanges the code for
 * an Authy access token through the Workslip API.
 */
export const completeAuthyCallback = async (): Promise<{ accessToken: string; returnTo: string }> => {
  const params = new URLSearchParams(window.location.search);
  const pkce = loadPkceState();
  clearAuthyLoginSession();
  window.history.replaceState(null, '', AUTHY_CALLBACK_PATH);

  const error = params.get('error');
  if (error) {
    throw new AuthyLoginError(
      error,
      error === 'access_denied' ? 'Authy gav ikke adgang til Workslip. Bed din administrator om en rolle.' : CANCELLED,
    );
  }

  const code = params.get('code');
  const state = params.get('state');
  if (!pkce || !code || !state || state !== pkce.state) {
    throw new AuthyLoginError('authy_state_mismatch', EXPIRED);
  }

  try {
    const exchanged = await apiClient.post(
      '/api/auth/authy/token',
      { code, codeVerifier: pkce.codeVerifier },
      { skipAuthRefresh: true, skipGlobalErrorToast: true },
    ) as unknown as AuthyCodeExchangeResponse;
    return { accessToken: exchanged.accessToken, returnTo: pkce.returnTo };
  } catch (exchangeError) {
    throw toAuthyLoginError(exchangeError);
  }
};

/** Signs in with the Authy access token; asks for an organization when Authy gives more than one. */
export const signInWithAuthy = async (accessToken: string, organizationId: string | null = null): Promise<AuthySignInResult> => {
  try {
    const auth = await apiClient.post(
      '/api/auth/authy-login',
      { accessToken, organizationId },
      { skipAuthRefresh: true, skipGlobalErrorToast: true },
    ) as unknown as AuthTokenResponse;
    return { kind: 'signedIn', auth };
  } catch (loginError) {
    const problem = readProblem(loginError);
    if (problem?.error === 'authy_organization_choice_required' && problem.organizations?.length) {
      return { kind: 'chooseOrganization', organizations: problem.organizations, message: problem.message };
    }

    throw toAuthyLoginError(loginError);
  }
};

const readProblem = (error: unknown): AuthyLoginProblem | null => {
  if (!isAxiosError(error)) return null;
  const data = error.response?.data as Partial<AuthyLoginProblem> | undefined;
  return data && typeof data.error === 'string' && typeof data.message === 'string'
    ? { error: data.error, message: data.message, organizations: data.organizations ?? null }
    : null;
};

const toAuthyLoginError = (error: unknown) => {
  const problem = readProblem(error);
  if (problem) return new AuthyLoginError(problem.error, problem.message);
  if (isAxiosError(error) && (!error.response || error.response.status >= 500)) {
    return new AuthyLoginError('authy_unavailable', UNAVAILABLE);
  }

  return new AuthyLoginError('authy_failed', GENERIC_FAILURE);
};

const loadPkceState = (): AuthyPkceState | null => {
  const raw = sessionStorage.getItem(AUTHY_PKCE_KEY);
  if (!raw) return null;

  try {
    const parsed = JSON.parse(raw) as Partial<AuthyPkceState>;
    if (
      typeof parsed.state !== 'string' || !parsed.state
      || typeof parsed.codeVerifier !== 'string' || !parsed.codeVerifier
      || typeof parsed.returnTo !== 'string'
      || typeof parsed.createdAt !== 'number'
      || Date.now() - parsed.createdAt > AUTHY_PKCE_MAX_AGE_MS
    ) {
      return null;
    }

    return {
      state: parsed.state,
      codeVerifier: parsed.codeVerifier,
      returnTo: sanitizeReturnTo(parsed.returnTo),
      createdAt: parsed.createdAt,
    };
  } catch {
    return null;
  }
};
