import { useCallback, useEffect, useRef, useState } from 'react';
import { Navigate, useNavigate } from 'react-router-dom';
import { Building2, Loader2 } from 'lucide-react';
import { FullscreenSystemState } from '../../../components/common/FullscreenSystemState';
import { useAuth } from '../../../providers/useAuth';
import { AUTH_TRANSITION_ATTRIBUTE } from '../../../providers/authContextValue';
import type { AuthTokenResponse, AuthyOrganizationChoice } from '../../../api/generated/models';
import { getAuthenticatedHomePath } from '../authenticatedDestination';
import {
  AuthyLoginError,
  clearAuthyLoginSession,
  completeAuthyCallback,
  signInWithAuthy,
} from '../api/authyLogin';

type CallbackState =
  | { kind: 'working' }
  | { kind: 'choose'; organizations: AuthyOrganizationChoice[]; message: string; pendingId: string | null }
  | { kind: 'error'; message: string };

const hasCallbackParameters = () => {
  const params = new URLSearchParams(window.location.search);
  return params.has('code') || params.has('error');
};

const endAuthTransition = () => {
  document.documentElement.removeAttribute(AUTH_TRANSITION_ATTRIBUTE);
};

/**
 * Where Authy sends the person back (`/auth/callback`). The Authy access token
 * lives only in this component's memory, for the organization choice at most.
 */
export const AuthyCallback = () => {
  const navigate = useNavigate();
  const { isAuthenticated, user, establishSession } = useAuth();
  const [isCallback] = useState(hasCallbackParameters);
  const [state, setState] = useState<CallbackState>({ kind: 'working' });
  const startedRef = useRef(false);
  const accessTokenRef = useRef<string | null>(null);
  const returnToRef = useRef('/app');

  const finish = useCallback((auth: AuthTokenResponse) => {
    accessTokenRef.current = null;
    establishSession(auth.token, auth.user.email, auth.user.role);
    const destination = returnToRef.current === '/app'
      ? getAuthenticatedHomePath(auth.user.role)
      : returnToRef.current;
    navigate(destination, { replace: true });
  }, [establishSession, navigate]);

  const fail = useCallback((error: unknown) => {
    accessTokenRef.current = null;
    endAuthTransition();
    setState({
      kind: 'error',
      message: error instanceof AuthyLoginError
        ? error.message
        : 'Vi kunne ikke logge dig ind med Authy. Prøv igen.',
    });
  }, []);

  useEffect(() => {
    // React StrictMode runs effects twice in development; an authorization code
    // can be exchanged only once.
    if (!isCallback || startedRef.current) return;
    startedRef.current = true;

    void (async () => {
      try {
        const { accessToken, returnTo } = await completeAuthyCallback();
        accessTokenRef.current = accessToken;
        returnToRef.current = returnTo;
        const result = await signInWithAuthy(accessToken);
        if (result.kind === 'signedIn') {
          finish(result.auth);
          return;
        }

        setState({ kind: 'choose', organizations: result.organizations, message: result.message, pendingId: null });
      } catch (error) {
        fail(error);
      }
    })();
  }, [fail, finish, isCallback]);

  const chooseOrganization = async (organizationId: string) => {
    if (state.kind !== 'choose' || state.pendingId) return;
    const accessToken = accessTokenRef.current;
    if (!accessToken) {
      fail(new AuthyLoginError('authy_state_mismatch', 'Login med Authy udløb. Prøv igen.'));
      return;
    }

    setState({ ...state, pendingId: organizationId });
    try {
      const result = await signInWithAuthy(accessToken, organizationId);
      if (result.kind === 'signedIn') {
        finish(result.auth);
        return;
      }

      fail(new AuthyLoginError('authy_failed', 'Vi kunne ikke logge dig ind med Authy. Prøv igen.'));
    } catch (error) {
      fail(error);
    }
  };

  const backToLogin = () => {
    accessTokenRef.current = null;
    clearAuthyLoginSession();
    endAuthTransition();
    navigate('/login', { replace: true });
  };

  if (!isCallback) {
    return <Navigate to={isAuthenticated ? getAuthenticatedHomePath(user?.role) : '/login'} replace />;
  }

  if (state.kind === 'error') {
    return (
      <FullscreenSystemState
        title="Login med Authy lykkedes ikke"
        message={state.message}
        isLoading={false}
        role="alert"
        actions={(
          <button id="authy-callback-back" type="button" className="btn btn-primary" onClick={backToLogin}>
            Tilbage til login
          </button>
        )}
      />
    );
  }

  if (state.kind === 'choose') {
    const busy = state.pendingId !== null;
    return (
      <div id="authy-choice-shell" className="app-container app-container-center auth-shell">
        <div className="bg-glow-wrapper" aria-hidden="true">
          <div className="bg-glow bg-glow-1" />
          <div className="bg-glow bg-glow-2" />
        </div>
        <div id="authy-choice-card" className="login-card" aria-busy={busy}>
          <div className="login-card-header">
            <h2 id="authy-choice-heading">Vælg virksomhed</h2>
            <p>{state.message}</p>
          </div>
          <div className="login-email-step" role="group" aria-labelledby="authy-choice-heading">
            {state.organizations.map((organization) => (
              <button
                key={organization.organizationId}
                id={`authy-organization-${organization.organizationId}`}
                type="button"
                className="btn btn-secondary login-submit-btn"
                onClick={() => void chooseOrganization(organization.organizationId)}
                disabled={busy}
              >
                {state.pendingId === organization.organizationId
                  ? <Loader2 className="animate-spin" size={18} aria-hidden="true" />
                  : <Building2 size={18} aria-hidden="true" />}
                <span>{organization.name}</span>
              </button>
            ))}
            <button id="authy-choice-cancel" type="button" className="login-otc-btn" onClick={backToLogin} disabled={busy}>
              Annuller
            </button>
          </div>
        </div>
      </div>
    );
  }

  return (
    <FullscreenSystemState
      title="Logger ind med Authy"
      message="Vi bekræfter din adgang i Authy og forbinder til Workslip."
    />
  );
};
