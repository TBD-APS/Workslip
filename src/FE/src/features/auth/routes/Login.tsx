import { lazy, Suspense, useCallback, useEffect, useRef, useState } from 'react';
import { Navigate, useNavigate } from 'react-router-dom';
import { KeyRound, Loader2, ShieldCheck } from 'lucide-react';
import { FullscreenSystemState } from '../../../components/common/FullscreenSystemState';
import { useAuth } from '../../../providers/useAuth';
import {
  AUTH_TRANSITION_ATTRIBUTE,
  USER_EMAIL_KEY,
  AuthStorage,
  clearReauthInFlight,
} from '../../../providers/authContextValue';
import { getAuthenticatedHomePath } from '../authenticatedDestination';
import {
  clearEntraLoginSession,
  completeEntraLogin,
  hasEntraLoginCallback,
  hasEntraLoginSession,
  InteractiveLoginRequiredError,
  LoginCancelledError,
  sanitizeReturnTo,
  startEntraLogin,
} from '../api/entraLogin';
import { isAuthyConfigured, startAuthyLogin, useAuthyLoginConfiguration } from '../api/authyLogin';

const OneTimeCodeLogin = lazy(() =>
  import('../components/OneTimeCodeLogin').then((module) => ({ default: module.OneTimeCodeLogin })),
);

const LOGIN_INTERRUPTED_MESSAGE = 'Login afbrudt. Klik på knappen for at prøve igen.';
const AUTH_LOADING_TITLE = 'Tjekker login';
const AUTH_LOADING_MESSAGE = 'Vi kontrollerer din session og forbinder til Workslip.';
const devLoginEnabled = import.meta.env.DEV;
const demoLoginEnabled = import.meta.env.VITE_DEMO_MODE === 'true';
const entraLoginConfigured = Boolean(
  import.meta.env.VITE_AZURE_AD_TENANT_ID?.trim()
  && import.meta.env.VITE_AZURE_AD_CLIENT_ID?.trim()
  && import.meta.env.VITE_AZURE_AD_SCOPE?.trim(),
);
const showMicrosoftLogin = !demoLoginEnabled && (entraLoginConfigured || !devLoginEnabled);

const beginAuthTransition = () => {
  document.documentElement.setAttribute(AUTH_TRANSITION_ATTRIBUTE, '');
};

const endAuthTransition = () => {
  document.documentElement.removeAttribute(AUTH_TRANSITION_ATTRIBUTE);
};

const isBackForwardNavigation = () =>
  typeof performance !== 'undefined' &&
  typeof performance.getEntriesByType === 'function' &&
  (performance.getEntriesByType('navigation')[0] as PerformanceNavigationTiming | undefined)?.type === 'back_forward';

export const Login = () => {
  const navigate = useNavigate();
  const { hasAuthToken, isAuthenticated, isLoading, user, establishSession } = useAuth();
  const [historyInterruptedLogin] = useState(() =>
    !hasEntraLoginCallback() && hasEntraLoginSession() && isBackForwardNavigation(),
  );
  const [isSubmitting, setIsSubmitting] = useState(() => {
    const params = new URLSearchParams(window.location.search);
    return !historyInterruptedLogin && (hasEntraLoginCallback() || params.get('reauth') === '1');
  });
  const [errorMsg, setErrorMsg] = useState<string | null>(
    historyInterruptedLogin ? LOGIN_INTERRUPTED_MESSAGE : null,
  );
  const [showOtcLogin, setShowOtcLogin] = useState(false);
  const [isReauth, setIsReauth] = useState(
    () => !historyInterruptedLogin && new URLSearchParams(window.location.search).get('reauth') === '1',
  );
  const reauthStartedRef = useRef(false);
  const authyConfiguration = useAuthyLoginConfiguration(!demoLoginEnabled);
  const showAuthyLogin = !demoLoginEnabled && isAuthyConfigured(authyConfiguration.data);

  const recoverToLogin = useCallback((message: string) => {
    clearReauthInFlight();
    clearEntraLoginSession();
    reauthStartedRef.current = false;
    endAuthTransition();
    window.history.replaceState(null, '', '/login');
    setErrorMsg(message);
    setIsSubmitting(false);
    setIsReauth(false);
  }, []);

  useEffect(() => {
    const handlePageShow = (event: PageTransitionEvent) => {
      if (!event.persisted || hasEntraLoginCallback() || !hasEntraLoginSession()) return;
      recoverToLogin(LOGIN_INTERRUPTED_MESSAGE);
    };

    window.addEventListener('pageshow', handlePageShow);
    return () => window.removeEventListener('pageshow', handlePageShow);
  }, [recoverToLogin]);

  useEffect(() => {
    if (reauthStartedRef.current) return;
    const params = new URLSearchParams(window.location.search);
    const isCallback = hasEntraLoginCallback();
    const isReauthRequest = params.get('reauth') === '1';
    if (historyInterruptedLogin) {
      clearReauthInFlight();
      clearEntraLoginSession();
      endAuthTransition();
      window.history.replaceState(null, '', '/login');
      return;
    }
    if (!isCallback && !isReauthRequest) return;

    beginAuthTransition();
    reauthStartedRef.current = true;

    const returnTo = sanitizeReturnTo(params.get('returnTo'));
    const loginHint = AuthStorage.getItem(USER_EMAIL_KEY)?.trim() || undefined;
    const startInteractiveLogin = () => startEntraLogin({
      returnTo,
      prompt: 'select_account',
      ...(loginHint ? { loginHint } : {}),
    });

    if (isCallback) {
      completeEntraLogin()
        .then((result) => {
          establishSession(result.auth.token, result.auth.user.email, result.auth.user.role);
          clearReauthInFlight();
          clearEntraLoginSession();
          const authenticatedReturnTo = result.returnTo === '/app'
            ? getAuthenticatedHomePath(result.auth.user.role)
            : result.returnTo;
          navigate(authenticatedReturnTo, { replace: true });
        })
        .catch((err: unknown) => {
          if (err instanceof InteractiveLoginRequiredError) {
            clearReauthInFlight();
            clearEntraLoginSession();
            window.history.replaceState(null, '', '/login');
            startInteractiveLogin().catch(() => {
              recoverToLogin('Sessionen udløb. Log ind med passkey for at fortsætte.');
            });
            return;
          }
          if (err instanceof LoginCancelledError) {
            recoverToLogin('Login afbrudt. Klik på knappen for at prøve igen.');
            return;
          }
          const message = (err as Error)?.message || 'Microsoft login fejlede. Prøv engangskode hvis passkey ikke virker.';
          recoverToLogin(message);
        });
      return;
    }

    if (!loginHint) {
      startInteractiveLogin().catch(() => {
        recoverToLogin('Sessionen udløb. Log ind med passkey for at fortsætte.');
      });
      return;
    }

    startEntraLogin({ returnTo, prompt: 'none', loginHint }).catch((err: unknown) => {
      if (err instanceof InteractiveLoginRequiredError) {
        clearReauthInFlight();
        startInteractiveLogin().catch(() => {
          recoverToLogin('Sessionen udløb. Log ind med passkey for at fortsætte.');
        });
        return;
      }
      recoverToLogin('Sessionen udløb. Log ind med passkey for at fortsætte.');
    });
  }, [establishSession, historyInterruptedLogin, navigate, recoverToLogin]);

  const handleMicrosoftLogin = async () => {
    setErrorMsg(null);
    beginAuthTransition();
    setIsSubmitting(true);
    try {
      const returnTo = sanitizeReturnTo(new URLSearchParams(window.location.search).get('returnTo'));
      await startEntraLogin({ returnTo });
    } catch (err: unknown) {
      clearEntraLoginSession();
      endAuthTransition();
      const message = (err as Error)?.message || 'Kunne ikke starte Microsoft login.';
      setErrorMsg(message);
      setIsSubmitting(false);
    }
  };

  const handleAuthyLogin = async () => {
    if (!authyConfiguration.data) return;

    setErrorMsg(null);
    beginAuthTransition();
    setIsSubmitting(true);
    try {
      const returnTo = new URLSearchParams(window.location.search).get('returnTo');
      await startAuthyLogin(authyConfiguration.data, returnTo);
    } catch (err: unknown) {
      endAuthTransition();
      setErrorMsg((err as Error)?.message || 'Kunne ikke starte login med Authy.');
      setIsSubmitting(false);
    }
  };

  const handleDemoLogin = async () => {
    if (!demoLoginEnabled) return;

    setErrorMsg(null);
    beginAuthTransition();
    setIsSubmitting(true);

    try {
      const { getDemoToken } = await import('../api/demoLogin');
      const response = await getDemoToken();
      establishSession(response.token, response.user.email, response.user.role);
      navigate(getAuthenticatedHomePath(response.user.role), { replace: true });
    } catch {
      endAuthTransition();
      setErrorMsg('Arbejdsrummet kunne ikke åbnes. Prøv igen om et øjeblik.');
      setIsSubmitting(false);
    }
  };

  const handleDevLogin = async (email: string) => {
    if (!devLoginEnabled) return;

    setErrorMsg(null);
    beginAuthTransition();
    setIsSubmitting(true);

    try {
      const { getDevToken } = await import('../api/devLogin');
      const response = await getDevToken(email);
      establishSession(response.token, response.user.email, response.user.role);
      navigate(getAuthenticatedHomePath(response.user.role), { replace: true });
    } catch {
      endAuthTransition();
      setErrorMsg(`Dev login failed - ${email} not found`);
      setIsSubmitting(false);
    }
  };

  const authyButton = (
    <button
      id="login-authy"
      type="button"
      className="btn btn-secondary login-submit-btn"
      onClick={() => void handleAuthyLogin()}
      disabled={isSubmitting}
    >
      <KeyRound size={18} aria-hidden="true" />
      <span>Log ind med Authy</span>
    </button>
  );

  if (isAuthenticated) {
    return <Navigate to={getAuthenticatedHomePath(user?.role)} replace />;
  }

  if (isReauth) {
    return (
      <FullscreenSystemState
        title={AUTH_LOADING_TITLE}
        message={AUTH_LOADING_MESSAGE}
        actions={(
          <button
            type="button"
            onClick={() => {
              clearReauthInFlight();
              clearEntraLoginSession();
              endAuthTransition();
              window.history.replaceState(null, '', '/login');
              setIsReauth(false);
              setIsSubmitting(false);
            }}
            className="system-state-link"
          >
            Annuller
          </button>
        )}
      />
    );
  }

  if (isSubmitting || (hasAuthToken && isLoading)) {
    return (
      <FullscreenSystemState
        title={AUTH_LOADING_TITLE}
        message={AUTH_LOADING_MESSAGE}
      />
    );
  }

  return (
    <div id="login-shell" className="app-container app-container-center auth-shell">
      <div className="bg-glow-wrapper">
        <div className="bg-glow bg-glow-1" />
        <div className="bg-glow bg-glow-2" />
      </div>

      <div id="login-card" className="login-card">
        {showOtcLogin ? (
          <Suspense
            fallback={(
              <div className="login-email-step" role="status" aria-live="polite">
                <Loader2 className="animate-spin" size={24} />
                <span>Vent venligst.. Indlæser modul</span>
              </div>
            )}
          >
            <OneTimeCodeLogin onBack={() => setShowOtcLogin(false)} />
          </Suspense>
        ) : (
          <>
            <div className="login-card-header">
              <div className="logo logo-center">
                <svg id="login-logo" className="logo-icon" width="32" height="32" viewBox="0 0 24 24" fill="none" aria-hidden="true">
                  <path d="M12 2L2 7L12 12L22 7L12 2Z" stroke="currentColor" strokeWidth="2" strokeLinecap="round" strokeLinejoin="round" />
                  <path d="M2 17L12 22L22 17" stroke="currentColor" strokeWidth="2" strokeLinecap="round" strokeLinejoin="round" />
                  <path d="M2 12L12 17L22 12" stroke="currentColor" strokeWidth="2" strokeLinecap="round" strokeLinejoin="round" />
                </svg>
              </div>
              <h2>{demoLoginEnabled
                ? 'Prøv Workslip'
                : devLoginEnabled && !entraLoginConfigured
                  ? 'Lokal Workslip'
                  : 'Log ind på Workslip'}</h2>
              <p>{demoLoginEnabled
                ? 'Prøv Workslip med eksempelopgaver. Du får kun administratoradgang i det separate arbejdsrum.'
                : devLoginEnabled && !entraLoginConfigured
                  ? 'Vælg en lokal udviklerrolle for at fortsætte. Microsoft-login er ikke nødvendigt i det lokale udviklingsmiljø.'
                  : 'Log ind med Microsoft passkey. Brug kun engangskode hvis passkey ikke virker eller du har fået ny telefon.'}</p>
            </div>

            {errorMsg && (
              <div className="login-error-banner">
                <Loader2 size={16} />
                {errorMsg}
              </div>
            )}

            {demoLoginEnabled && (
              <div className="login-email-step" aria-label="Prøv Workslip">
                <button
                  type="button"
                  className="btn btn-primary login-submit-btn"
                  id="login-example-workspace"
                  onClick={() => void handleDemoLogin()}
                  disabled={isSubmitting}
                >
                  <ShieldCheck size={18} />
                  <span>Åbn arbejdsrummet</span>
                </button>
                <small>Eksempelopgaverne kan nulstilles uden at påvirke andre arbejdsrum.</small>
              </div>
            )}

            {showMicrosoftLogin && (
              <div className="login-email-step">
                <button
                  id="login-microsoft"
                  type="button"
                  className="btn btn-primary login-submit-btn"
                  onClick={handleMicrosoftLogin}
                  disabled={isSubmitting}
                >
                  {isSubmitting ? <Loader2 className="animate-spin" size={18} /> : <ShieldCheck size={18} />}
                  <span>{isSubmitting ? 'Sender til Microsoft...' : 'Log ind med Microsoft passkey'}</span>
                </button>

                {showAuthyLogin && authyButton}

                <button
                  id="login-otc"
                  type="button"
                  onClick={() => setShowOtcLogin(true)}
                  className="login-otc-btn"
                >
                  Mistet dit login? Modtag engangskode
                </button>
              </div>
            )}

            {showAuthyLogin && !showMicrosoftLogin && (
              <div className="login-email-step">{authyButton}</div>
            )}

            {devLoginEnabled && (
              <div className="login-email-step" aria-label="Developer login">
                {[
                  { id: 'login-dev-user', label: 'Dev Login · User', email: 'user@17v3ygzs.mailosaur.net' },
                  { id: 'login-dev-auditor', label: 'Dev Login · Auditor', email: 'auditor@17v3ygzs.mailosaur.net' },
                  { id: 'login-dev-admin', label: 'Dev Login · Admin', email: 'admin@17v3ygzs.mailosaur.net' },
                  { id: 'login-dev-superadmin', label: 'Dev Login · Superadmin', email: 'superadmin@17v3ygzs.mailosaur.net' },
                ].map((entry) => (
                  <button
                    id={entry.id}
                    key={entry.email}
                    type="button"
                    onClick={() => void handleDevLogin(entry.email)}
                    disabled={isSubmitting}
                    className="btn btn-secondary login-submit-btn"
                  >
                    {entry.label}
                  </button>
                ))}
              </div>
            )}
          </>
        )}
      </div>
    </div>
  );
};
