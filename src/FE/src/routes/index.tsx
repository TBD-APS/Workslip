import { WifiOff } from 'lucide-react';
import { createElement, lazy, Suspense, useEffect, useState } from 'react';
import { Navigate, Outlet, createBrowserRouter, useLocation, useNavigate } from 'react-router-dom';
import { ErrorBoundary } from 'react-error-boundary';
import { reportFrontendError } from '../applicationInsights';
import { FullscreenSystemState } from '../components/common/FullscreenSystemState';
import { NotFoundPage } from '../components/common/NotFoundPage';
import { Login } from '../features/auth/routes/Login';
import { AuthyCallback } from '../features/auth/routes/AuthyCallback';
import { ErrorFallback } from '../providers/ErrorFallback';
import { RoleGuard } from '../providers/permissions';
import { FeatureGate } from '../providers/moduleAccess';
import { useAuth } from '../providers/useAuth';
import { isRefreshRejectedByServer, refreshAccessToken } from '../lib/axios';

const AUTH_STARTUP_GRACE_MS = 15_000;

const InviteAccept = lazy(() =>
  import('../features/auth/routes/InviteAccept').then((module) => ({ default: module.InviteAccept })),
);
const AppLayout = lazy(() =>
  import('../components/layouts/AppLayout').then((module) => ({ default: module.AppLayout })),
);
const Overview = lazy(() =>
  import('../features/overview/routes/Overview').then((module) => ({ default: module.Overview })),
);
const JobList = lazy(() =>
  import('../features/jobs/routes/JobList').then((module) => ({ default: module.JobList })),
);
const JobCreate = lazy(() =>
  import('../features/jobs/routes/JobCreate').then((module) => ({ default: module.JobCreate })),
);
const SimpleJobCreate = lazy(() =>
  import('../features/jobs/routes/SimpleJobCreate').then((module) => ({ default: module.SimpleJobCreate })),
);
const Create = lazy(() =>
  import('../features/create/routes/Create').then((module) => ({ default: module.Create })),
);
const UserList = lazy(() =>
  import('../features/users/routes/UserList').then((module) => ({ default: module.UserList })),
);
const UserDetail = lazy(() =>
  import('../features/users/routes/UserDetailWithRate').then((module) => ({ default: module.UserDetailWithRate })),
);
const CustomerList = lazy(() =>
  import('../features/customers/routes/CustomerList').then((module) => ({ default: module.CustomerList })),
);
const CreateCustomerPage = lazy(() =>
  import('../features/customers/routes/CreateCustomerPage').then((module) => ({ default: module.CreateCustomerPage })),
);
const EditCustomerPage = lazy(() =>
  import('../features/customers/routes/EditCustomerPage').then((module) => ({ default: module.EditCustomerPage })),
);
const MyWorksheets = lazy(() =>
  import('../features/worksheets/routes/MyWorksheets').then((module) => ({ default: module.MyWorksheets })),
);
const CustomerDetail = lazy(() =>
  import('../features/customers/routes/CustomerDetail').then((module) => ({ default: module.CustomerDetail })),
); // eslint-disable-next-line react-refresh/only-export-components
const InventoryPage = lazy(() =>
  import('../features/inventory/routes/InventoryPage').then((module) => ({ default: module.InventoryPage })),
); // eslint-disable-next-line react-refresh/only-export-components
const InventoryOnboarding = lazy(() =>
  import('../features/inventory/routes/InventoryOnboarding').then((module) => ({ default: module.InventoryOnboarding })),
);
const docsPageElement = createElement(lazy(() =>
  import('../features/docs/DocsPage').then((module) => ({ default: module.DocsPage })),
));
const Settings = lazy(() =>
  import('../features/settings/routes/Settings').then((module) => ({ default: module.Settings })),
);
const billingGuidePageElement = createElement(lazy(() =>
  import('../features/settings/routes/BillingGuide').then((module) => ({ default: module.BillingGuide })),
));
const AuditorReportList = lazy(() =>
  import('../features/auditor/routes/AuditorReportList').then((module) => ({ default: module.AuditorReportList })),
);
const AuditorReportDetail = lazy(() =>
  import('../features/auditor/routes/AuditorReportDetail').then((module) => ({ default: module.AuditorReportDetail })),
);
const Profile = lazy(() =>
  import('../features/settings/routes/Profile').then((module) => ({ default: module.Profile })),
);
const LegalPage = lazy(() =>
  import('../features/legal').then((module) => ({ default: module.LegalPage })),
);
const SuperAdmin = lazy(() =>
  import('../features/superadmin/routes/SuperAdmin').then((module) => ({ default: module.SuperAdmin })),
);
// eslint-disable-next-line react-refresh/only-export-components
const SuperAdminStatistics = lazy(() =>
  import('../features/superadmin/routes/SuperAdminStatistics').then((module) => ({ default: module.SuperAdminStatistics })),
);
const CacheDiagnostics = lazy(() =>
  import('../features/superadmin/routes/CacheDiagnostics').then((module) => ({ default: module.CacheDiagnostics })),
); // eslint-disable-next-line react-refresh/only-export-components
const Lederanalyse = lazy(() =>
  import('../features/leader-analysis/routes/Lederanalyse').then((module) => ({ default: module.Lederanalyse })),
);

const loadJobEntryRoute = () =>
  import('../features/jobs/routes/JobEntryRoute').then((module) => ({ Component: module.JobEntryRoute }));

interface StartupRecoveryProps {
  isRetrying: boolean;
  stillOffline: boolean;
  onRetry: () => void;
  onReload: () => void;
  onLogin: () => void;
}

const StartupRecovery = ({ isRetrying, stillOffline, onRetry, onReload, onLogin }: StartupRecoveryProps) => (
  <FullscreenSystemState
    title="Forbindelsen tager længere tid end normalt"
    message={stillOffline
      ? 'Stadig ingen forbindelse. Du er stadig logget ind – prøv igen om lidt.'
      : 'Det kan skyldes en langsom forbindelse. Du er stadig logget ind.'}
    isLoading={isRetrying}
    icon={<WifiOff size={28} />}
    role="alert"
    actions={(
      <>
        <button
          id="startup-retry-button"
          type="button"
          className="btn btn-primary"
          onClick={onRetry}
          disabled={isRetrying}
        >
          {isRetrying ? 'Prøver igen...' : 'Prøv igen'}
        </button>
        <button
          type="button"
          className="btn btn-secondary"
          onClick={onReload}
          disabled={isRetrying}
        >
          Genindlæs appen
        </button>
        <button
          id="startup-login-button"
          type="button"
          className="system-state-link"
          onClick={onLogin}
          disabled={isRetrying}
        >
          Log ind igen
        </button>
      </>
    )}
  />
);

/**
 * A stored token and a loaded user are separate states. Temporary API startup
 * failures must not clear a potentially valid session or leave the app spinning
 * indefinitely.
 */
const ProtectedRoute = ({ children }: { children: React.ReactNode }) => {
  const { hasAuthToken, isAuthenticated, isLoading, clearLocalSession, meQuery } = useAuth();
  const location = useLocation();
  const navigate = useNavigate();
  const [startupTimedOut, setStartupTimedOut] = useState(false);
  const [retryAttempt, setRetryAttempt] = useState(0);
  const [isRetrying, setIsRetrying] = useState(false);
  const [stillOffline, setStillOffline] = useState(false);

  const returnTo = `${location.pathname}${location.search}${location.hash}`;
  const loginUrl = `/login?returnTo=${encodeURIComponent(returnTo)}`;

  useEffect(() => {
    if (!hasAuthToken || isAuthenticated) return undefined;

    const timer = window.setTimeout(() => {
      setStartupTimedOut(true);
    }, AUTH_STARTUP_GRACE_MS);

    return () => window.clearTimeout(timer);
  }, [hasAuthToken, isAuthenticated, retryAttempt]);

  const handleRetry = async () => {
    setIsRetrying(true);
    setStartupTimedOut(false);
    setRetryAttempt((attempt) => attempt + 1);

    try {
      await meQuery.refetch();
    } catch {
      // Query state keeps the recovery screen visible.
    } finally {
      setIsRetrying(false);
    }
  };

  const handleLogin = async () => {
    setIsRetrying(true);
    setStillOffline(false);
    try {
      // The session on the server usually still works, for example when a phone was
      // just slow to wake up. Renew it first; only a session the server refuses
      // sends the user to the sign-in page.
      await refreshAccessToken();
      setStartupTimedOut(false);
      setRetryAttempt((attempt) => attempt + 1);
      await meQuery.refetch();
      return;
    } catch (error) {
      if (!isRefreshRejectedByServer(error)) {
        setStillOffline(true);
        return;
      }
    } finally {
      setIsRetrying(false);
    }

    clearLocalSession();
    navigate(loginUrl, { replace: true });
  };

  if (isAuthenticated) {
    return <>{children}</>;
  }

  if (!hasAuthToken) {
    return <Navigate to={loginUrl} replace />;
  }

  if (startupTimedOut || meQuery.isError) {
    return (
      <StartupRecovery
        isRetrying={isRetrying}
        stillOffline={stillOffline}
        onRetry={() => { void handleRetry(); }}
        onReload={() => window.location.reload()}
        onLogin={() => { void handleLogin(); }}
      />
    );
  }

  if (isLoading || meQuery.isPending) {
    return (
      <FullscreenSystemState
        title="Tjekker login"
        message="Vi kontrollerer din session og forbinder til Workslip."
      />
    );
  }

  return (
    <StartupRecovery
      isRetrying={isRetrying}
      stillOffline={stillOffline}
      onRetry={() => { void handleRetry(); }}
      onReload={() => window.location.reload()}
      onLogin={() => { void handleLogin(); }}
    />
  );
};

function RouteLoadingFallback() {
  return <div className="protected-route-loading">Indlæser siden...</div>;
}

function RootErrorBoundary() {
  return (
    <ErrorBoundary
      FallbackComponent={ErrorFallback}
      onError={(error, info) => reportFrontendError(error, 'react.error-boundary', { componentStack: info.componentStack ?? '' })}
      onReset={() => window.location.reload()}
    >
      <Suspense fallback={<RouteLoadingFallback />}>
        <Outlet />
      </Suspense>
    </ErrorBoundary>
  );
}

// The router is intentionally exported from this route module; Fast Refresh only
// applies to the component definitions above, while the router instance is consumed
// by the application bootstrap.
// eslint-disable-next-line react-refresh/only-export-components
export const router = createBrowserRouter([
  {
    element: <RootErrorBoundary />,
    children: [
      { path: '/', element: <Login /> },
      { path: '/login', element: <Login /> },
      { path: '/auth/callback', element: <AuthyCallback /> },
      { path: '/invite/callback', element: <InviteAccept /> },
      { path: '/invite/:token', element: <InviteAccept /> },
      {
        path: '/app',
        element: (
          <ProtectedRoute>
            <AppLayout />
          </ProtectedRoute>
        ),
        children: [
          { index: true, element: <JobList /> },
          { path: 'overblik', element: <Overview /> },
          { path: 'timer', element: <RoleGuard permission="worksheet:view"><MyWorksheets /></RoleGuard> },
          { path: 'lager', element: <FeatureGate module="inventory" fallback={<Navigate to="/app" replace />}><InventoryPage /></FeatureGate> },
          { path: 'lager/opsaetning', element: <FeatureGate module="inventory" fallback={<Navigate to="/app" replace />}><RoleGuard permission="user:manage"><InventoryOnboarding /></RoleGuard></FeatureGate> },
          { path: 'create', element: <Create /> },
          { path: 'job/new', element: <FeatureGate module="compliance-evidence" fallback={<Navigate to="/app/job/simple/new" replace />}><RoleGuard permission="job:create"><JobCreate /></RoleGuard></FeatureGate> },
          { path: 'job/simple/new', element: <RoleGuard permission="job:create"><SimpleJobCreate /></RoleGuard> },
          { path: 'job/:id', lazy: loadJobEntryRoute },
          { path: 'completed/:id', lazy: loadJobEntryRoute },
          { path: 'users', element: <RoleGuard permission="user:manage"><UserList /></RoleGuard> },
          { path: 'users/:id', element: <RoleGuard permission="user:manage"><UserDetail /></RoleGuard> },
          { path: 'customers', element: <RoleGuard permission="customer:view"><CustomerList /></RoleGuard> },
          { path: 'customers/new', element: <RoleGuard permission="customer:edit"><CreateCustomerPage /></RoleGuard> },
          { path: 'customers/:id', element: <RoleGuard permission="customer:view"><CustomerDetail /></RoleGuard> },
          { path: 'customers/:id/edit', element: <RoleGuard permission="customer:edit"><EditCustomerPage /></RoleGuard> },
          { path: 'docs', element: <FeatureGate module="compliance-evidence" fallback={<Navigate to="/app" replace />}><RoleGuard permission="docs:view">{docsPageElement}</RoleGuard></FeatureGate> },
          { path: 'docs/new', element: <RoleGuard permission="docs:edit">{docsPageElement}</RoleGuard> },
          { path: 'docs/:id', element: <RoleGuard permission="docs:view">{docsPageElement}</RoleGuard> },
          { path: 'auditor', element: <RoleGuard permission="report:view"><AuditorReportList /></RoleGuard> },
          { path: 'auditor/:organizationId/reports/:jobId', element: <RoleGuard permission="report:view"><AuditorReportDetail /></RoleGuard> },
          { path: 'lederanalyse', element: <RoleGuard permission="leader-analysis:view"><Lederanalyse /></RoleGuard> },
          { path: 'profil', element: <Profile /> },
          { path: 'settings', element: <RoleGuard permission="user:manage"><Settings /></RoleGuard> },
          { path: 'settings/billing-guide', element: <RoleGuard permission="user:manage">{billingGuidePageElement}</RoleGuard> },
          { path: 'legal/:type', element: <LegalPage /> },
        ],
      },
      {
        path: '/superadmin',
        element: (
          <ProtectedRoute>
            <AppLayout />
          </ProtectedRoute>
        ),
        children: [
          {
            index: true,
            element: (
              <RoleGuard permission="organization:manage" redirectTo="/app">
                <SuperAdmin />
              </RoleGuard>
            ),
          },
          {
            path: 'statistik',
            element: (
              <RoleGuard permission="organization:manage" redirectTo="/app">
                <SuperAdminStatistics />
              </RoleGuard>
            ),
          },
          {
            path: 'cache',
            element: (
              <RoleGuard permission="organization:manage" redirectTo="/app">
                <CacheDiagnostics />
              </RoleGuard>
            ),
          },
        ],
      },
      {
        path: '*',
        element: <NotFoundPage />,
      },
    ],
  },
]);