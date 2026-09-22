import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useCallback } from 'react';
import { BrowserRouter, Navigate, Route, Routes } from 'react-router-dom';
import { ApiRequestError, describeApiError } from './api/request';
import { fetchSession, fetchSetupStatus, logout, type SessionResponse } from './api/auth';
import { AppLayout } from './components/AppLayout';
import { DevicesPage } from './pages/DevicesPage';
import { AuthStatusPage } from './pages/AuthStatusPage';
import { LibraryPage } from './pages/LibraryPage';
import { LoginPage } from './pages/LoginPage';
import { NotFoundPage } from './pages/NotFoundPage';
import { SetupPage } from './pages/SetupPage';
import { UnavailablePage } from './pages/UnavailablePage';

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

function SignedInRoutes({ session }: { session: SessionResponse }) {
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
        queryClient.setQueryData(sessionQueryKey, signedOutSession);
      }
    },
    onSuccess: () => {
      queryClient.setQueryData(sessionQueryKey, signedOutSession);
    },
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
            onLogout={() => logoutMutation.mutate()}
          />
        }
      >
        <Route index element={<LibraryPage />} />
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
            <UnavailablePage
              description="A server-backed record of library and delivery changes."
              name="Activity"
            />
          }
        />
        <Route
          path="settings"
          element={
            <UnavailablePage
              description="Account and server configuration for this installation."
              name="Settings"
            />
          }
        />
        <Route path="*" element={<NotFoundPage />} />
      </Route>
    </Routes>
  );
}

export function AppRoutes() {
  const queryClient = useQueryClient();
  const setupQuery = useQuery({
    queryKey: setupStatusQueryKey,
    queryFn: ({ signal }) => fetchSetupStatus(signal),
    refetchOnWindowFocus: false,
    retry: false,
  });
  const sessionQuery = useQuery({
    queryKey: sessionQueryKey,
    queryFn: ({ signal }) => fetchSession(signal),
    enabled: setupQuery.data?.isConfigured === true,
    refetchOnWindowFocus: false,
    retry: false,
  });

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

  return <SignedInRoutes session={sessionQuery.data} />;
}

export function App() {
  return (
    <BrowserRouter>
      <AppRoutes />
    </BrowserRouter>
  );
}
