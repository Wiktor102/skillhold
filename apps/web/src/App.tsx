import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { lazy, Suspense, useCallback, useEffect, useState } from 'react';
import {
  createBrowserRouter,
  Navigate,
  Route,
  RouterProvider,
  Routes,
  useParams,
} from 'react-router-dom';
import { ApiRequestError, describeApiError } from './api/request';
import { fetchSession, fetchSetupStatus, logout, type SessionResponse } from './api/auth';
import { AppLayout } from './components/AppLayout';
import { DevicesPage } from './pages/DevicesPage';
import { AuthStatusPage } from './pages/AuthStatusPage';
import { LibraryPage } from './pages/LibraryPage';
import { LoginPage } from './pages/LoginPage';
import { NotFoundPage } from './pages/NotFoundPage';
import { SetupPage } from './pages/SetupPage';
import { useConfirmDiscard } from './hooks/useUnsavedChanges';
import { UnsavedChangesProvider } from './components/UnsavedChangesProvider';
import { useDashboardEvents } from './hooks/useDashboardEvents';
import { notifySessionChanged, sessionChangedEvent } from './api/sessionEvents';
const SkillPage = lazy(() => import('./pages/SkillPage').then((m) => ({ default: m.SkillPage })));
const LocalSkillPage = lazy(() =>
  import('./pages/LocalSkillPage').then((m) => ({ default: m.LocalSkillPage })),
);
const ActivityPage = lazy(() =>
  import('./pages/ActivityPage').then((m) => ({ default: m.ActivityPage })),
);
const ConflictPage = lazy(() =>
  import('./pages/ConflictPage').then((m) => ({ default: m.ConflictPage })),
);
const SettingsPage = lazy(() =>
  import('./pages/SettingsPage').then((m) => ({ default: m.SettingsPage })),
);

const setupStatusQueryKey = ['setup-status'] as const;
const sessionQueryKey = ['auth-session'] as const;
const signedOutSession: SessionResponse = {
  isAuthenticated: false,
  expiresAt: null,
  csrfToken: null,
};

function isUnauthenticatedSessionError(error: unknown): boolean {
  return error instanceof ApiRequestError && error.status === 401;
}

function LocalSkillRoute(props: { csrfToken: string | null; onSessionExpired?: () => void }) {
  const { deviceId, skillId } = useParams();
  return <LocalSkillPage key={`${deviceId}:${skillId}`} {...props} />;
}

function SignedInRoutes({
  session,
  onSignedOut,
}: {
  session: SessionResponse;
  onSignedOut: () => void;
}) {
  const connectionState = useDashboardEvents();
  const confirmDiscard = useConfirmDiscard();
  const queryClient = useQueryClient();
  const logoutMutation = useMutation({
    mutationFn: () => {
      if (session.csrfToken === null) {
        throw new Error(
          'Your session did not include a CSRF token. Refresh the page and sign in again.',
        );
      }

      return logout(session.csrfToken);
    },
    onError: (error) => {
      if (isUnauthenticatedSessionError(error)) {
        onSignedOut();
      }
    },
    onSuccess: onSignedOut,
  });

  const handleSessionExpired = useCallback(() => {
    queryClient.setQueryData(sessionQueryKey, signedOutSession);
  }, [queryClient]);

  return (
    <Routes>
      <Route
        element={
          <AppLayout
            isLoggingOut={logoutMutation.isPending}
            logoutError={logoutMutation.isError ? describeApiError(logoutMutation.error) : null}
            onLogout={() => {
              if (confirmDiscard()) logoutMutation.mutate();
            }}
            connectionState={connectionState}
          />
        }
      >
        <Route
          index
          element={
            <LibraryPage csrfToken={session.csrfToken} onSessionExpired={handleSessionExpired} />
          }
        />
        <Route
          path="skills/:skillId"
          element={
            <SkillPage csrfToken={session.csrfToken} onSessionExpired={handleSessionExpired} />
          }
        />
        <Route
          path="devices/:deviceId/local/:skillId"
          element={
            <LocalSkillRoute
              csrfToken={session.csrfToken}
              onSessionExpired={handleSessionExpired}
            />
          }
        />
        <Route
          path="conflicts"
          element={
            <ConflictPage csrfToken={session.csrfToken} onSessionExpired={handleSessionExpired} />
          }
        />
        <Route path="library" element={<Navigate replace to="/" />} />
        <Route
          path="devices"
          element={
            <DevicesPage csrfToken={session.csrfToken} onSessionExpired={handleSessionExpired} />
          }
        />
        <Route
          path="activity"
          element={
            <ActivityPage csrfToken={session.csrfToken} onSessionExpired={handleSessionExpired} />
          }
        />
        <Route
          path="settings"
          element={
            <SettingsPage
              csrfToken={session.csrfToken}
              sessionExpiresAt={session.expiresAt}
              onLogout={() => {
                if (confirmDiscard()) logoutMutation.mutate();
              }}
              isLoggingOut={logoutMutation.isPending}
              onSessionExpired={handleSessionExpired}
            />
          }
        />
        <Route path="*" element={<NotFoundPage />} />
      </Route>
    </Routes>
  );
}

function AuthenticatedAppRoutes() {
  const [retainedSession, setRetainedSession] = useState<SessionResponse | null>(null);
  const queryClient = useQueryClient();
  useEffect(() => {
    const refreshSession = () => {
      void queryClient.invalidateQueries({ queryKey: sessionQueryKey });
    };
    window.addEventListener(sessionChangedEvent, refreshSession);
    const channel =
      typeof BroadcastChannel !== 'undefined' ? new BroadcastChannel('skillhold-session') : null;
    if (channel) channel.onmessage = refreshSession;
    return () => {
      window.removeEventListener(sessionChangedEvent, refreshSession);
      channel?.close();
    };
  }, [queryClient]);
  const setupQuery = useQuery({
    queryKey: setupStatusQueryKey,
    queryFn: ({ signal }) => fetchSetupStatus(signal),
    refetchOnWindowFocus: false,
    retry: false,
  });
  const sessionQuery = useQuery({
    queryKey: sessionQueryKey,
    queryFn: async ({ signal }) => {
      try {
        return await fetchSession(signal);
      } catch (error) {
        // A 401 is authoritative even when React Query retains older data.
        // Keep it signed out through later network failures until login succeeds.
        if (isUnauthenticatedSessionError(error)) return signedOutSession;
        throw error;
      }
    },
    enabled: setupQuery.data?.isConfigured === true,
    refetchOnWindowFocus: false,
    retry: false,
  });
  useEffect(() => {
    if (sessionQuery.data?.isAuthenticated) {
      void queryClient.invalidateQueries({
        predicate: (query) => !['auth-session', 'setup-status'].includes(String(query.queryKey[0])),
      });
    }
  }, [queryClient, sessionQuery.data?.isAuthenticated, sessionQuery.data?.csrfToken]);

  if (sessionQuery.data?.isAuthenticated && sessionQuery.data !== retainedSession) {
    setRetainedSession(sessionQuery.data);
  }
  const signOut = () => {
    setRetainedSession(null);
    queryClient.setQueryData(sessionQueryKey, signedOutSession);
    notifySessionChanged();
    queryClient.removeQueries({
      predicate: (query) => !['auth-session', 'setup-status'].includes(String(query.queryKey[0])),
    });
  };
  if (retainedSession) {
    const authenticated = sessionQuery.data?.isAuthenticated === true;
    const activeSession = authenticated
      ? sessionQuery.data!
      : { ...retainedSession, csrfToken: null };
    return (
      <>
        {authenticated && sessionQuery.isError ? (
          <p role="status">
            Could not check your session. {describeApiError(sessionQuery.error)}{' '}
            <button
              type="button"
              disabled={sessionQuery.isFetching}
              onClick={() => void sessionQuery.refetch()}
            >
              Retry session check
            </button>
          </p>
        ) : null}
        <div inert={!authenticated}>
          <Suspense fallback={<p role="status">Loading page…</p>}>
            <SignedInRoutes session={activeSession} onSignedOut={signOut} />
          </Suspense>
        </div>
        {!authenticated ? (
          <div
            className="reauth-overlay"
            role="dialog"
            aria-modal="true"
            aria-label="Sign in again"
          >
            <div className="reauth-panel">
              <p role="status">
                Your session ended. Sign in to continue. Unsaved edits remain open.
              </p>
              <LoginPage
                onComplete={() => {
                  void queryClient.refetchQueries({ queryKey: sessionQueryKey });
                  void queryClient.invalidateQueries({
                    predicate: (query) =>
                      !['auth-session', 'setup-status'].includes(String(query.queryKey[0])),
                  });
                }}
              />
            </div>
          </div>
        ) : null}
      </>
    );
  }

  if (setupQuery.isPending) {
    return (
      <AuthStatusPage
        message="Checking whether this server has an owner account yet."
        title="Checking server setup"
      />
    );
  }

  if (setupQuery.isError) {
    return (
      <AuthStatusPage
        error
        message={describeApiError(setupQuery.error)}
        onRetry={() => void setupQuery.refetch()}
        title="Server setup unavailable"
      />
    );
  }

  if (!setupQuery.data.isConfigured) {
    return (
      <SetupPage
        onComplete={() => {
          queryClient.setQueryData(setupStatusQueryKey, { isConfigured: true });
          queryClient.removeQueries({ queryKey: sessionQueryKey });
        }}
      />
    );
  }

  if (sessionQuery.isPending) {
    return <AuthStatusPage message="Checking your signed-in session." title="Checking session" />;
  }

  if (sessionQuery.isError && !isUnauthenticatedSessionError(sessionQuery.error)) {
    return (
      <AuthStatusPage
        error
        message={describeApiError(sessionQuery.error)}
        onRetry={() => void sessionQuery.refetch()}
        title="Session unavailable"
      />
    );
  }

  if (sessionQuery.isError || !sessionQuery.data.isAuthenticated) {
    return (
      <LoginPage
        onComplete={() => {
          void queryClient.refetchQueries({ queryKey: sessionQueryKey });
        }}
      />
    );
  }

  return (
    <Suspense fallback={<p role="status">Loading page…</p>}>
      <SignedInRoutes session={sessionQuery.data} onSignedOut={signOut} />
    </Suspense>
  );
}

export function AppRoutes() {
  return (
    <UnsavedChangesProvider>
      <AuthenticatedAppRoutes />
    </UnsavedChangesProvider>
  );
}
const router = createBrowserRouter([{ path: '*', element: <AppRoutes /> }]);
export function App() {
  return <RouterProvider router={router} />;
}
