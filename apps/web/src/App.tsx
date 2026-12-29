import { useServerConnection } from "./hooks/useServerConnection";
import { ServerConnectionProvider } from "./components/ServerConnectionProvider";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { lazy, Suspense, useEffect, useState } from "react";
import { createBrowserRouter, Navigate, Route, RouterProvider, Routes, useLocation, useParams } from "react-router-dom";
import { ApiRequestError, describeApiError, isNetworkError } from "./api/request";
import { logout, signedOutSession, type SessionResponse } from "./api/auth";
import { currentSessionQuery, isWorkspaceQuery, setupStatusQuery } from "./api/queries";
import { AppLayout } from "./components/AppLayout";
import { SessionExpiredScreen } from "./components/SessionExpiredScreen";
import { ConflictsRedirect } from "./pages/ConflictsRedirect";
import { DevicesPage } from "./pages/DevicesPage";
import { AuthStatusPage } from "./pages/AuthStatusPage";
import { LibraryPage } from "./pages/LibraryPage";
import { LoginPage } from "./pages/LoginPage";
import { NotFoundPage } from "./pages/NotFoundPage";
import { SetupPage } from "./pages/SetupPage";
import { useConfirmDiscard } from "./hooks/useUnsavedChanges";
import { UnsavedChangesProvider } from "./components/UnsavedChangesProvider";
import { useDashboardEvents } from "./hooks/useDashboardEvents";
import { notifySessionChanged, sessionChangedEvent } from "./api/sessionEvents";
const SkillPage = lazy(() => import("./pages/SkillPage").then(m => ({ default: m.SkillPage })));
const LocalSkillPage = lazy(() => import("./pages/LocalSkillPage").then(m => ({ default: m.LocalSkillPage })));
const ActivityPage = lazy(() => import("./pages/ActivityPage").then(m => ({ default: m.ActivityPage })));
const UpdatesPage = lazy(() => import("./pages/UpdatesPage").then(m => ({ default: m.UpdatesPage })));

function LocalSkillRoute(props: { csrfToken: string | null }) {
	const { deviceId, skillId } = useParams();
	return <LocalSkillPage key={`${deviceId}:${skillId}`} {...props} />;
}

function LibraryRedirect() {
	const { search } = useLocation();
	return <Navigate replace to={{ pathname: "/", search }} />;
}

function SignedInRoutes({ session, onSignedOut }: { session: SessionResponse; onSignedOut: () => void }) {
	const connectionState = useDashboardEvents();
	const { isUnavailable } = useServerConnection();
	const csrfToken = session.csrfToken;
	const confirmDiscard = useConfirmDiscard();
	const logoutMutation = useMutation({
		mutationFn: () => {
			if (session.csrfToken === null) {
				throw new Error("Your session did not include a CSRF token. Refresh the page and sign in again.");
			}

			return logout(session.csrfToken);
		},
		onError: error => {
			if (error instanceof ApiRequestError && error.status === 401) onSignedOut();
		},
		onSuccess: onSignedOut
	});

	return (
		<Routes>
			<Route
				element={
					<AppLayout
						isLoggingOut={logoutMutation.isPending}
						logoutError={
							logoutMutation.isError && !isNetworkError(logoutMutation.error)
								? describeApiError(logoutMutation.error)
								: null
						}
						onLogout={() => {
							if (!isUnavailable && confirmDiscard()) logoutMutation.mutate();
						}}
						connectionState={connectionState}
					/>
				}
			>
				<Route index element={<LibraryPage csrfToken={csrfToken} />} />
				<Route path="skills/:skillId" element={<SkillPage csrfToken={csrfToken} />} />
				<Route path="devices/:deviceId/local/:skillId" element={<LocalSkillRoute csrfToken={csrfToken} />} />
				<Route path="conflicts" element={<ConflictsRedirect />} />
				<Route path="library" element={<LibraryRedirect />} />
				<Route path="settings" element={<LibraryRedirect />} />
				<Route path="devices" element={<DevicesPage csrfToken={csrfToken} />} />
				<Route path="updates" element={<UpdatesPage />} />
				<Route path="activity" element={<ActivityPage />} />
				<Route path="*" element={<NotFoundPage />} />
			</Route>
		</Routes>
	);
}

function AuthenticatedAppRoutes() {
	const [retainedSession, setRetainedSession] = useState<SessionResponse | null>(null);
	const queryClient = useQueryClient();
	useEffect(() => {
		// A failed request can be older than the current session, so the server decides whether it ended.
		const refreshSession = () => {
			void queryClient.invalidateQueries({ queryKey: currentSessionQuery.queryKey });
		};
		window.addEventListener(sessionChangedEvent, refreshSession);
		const channel = typeof BroadcastChannel !== "undefined" ? new BroadcastChannel("skillhold-session") : null;
		if (channel) channel.onmessage = refreshSession;
		return () => {
			window.removeEventListener(sessionChangedEvent, refreshSession);
			channel?.close();
		};
	}, [queryClient]);
	const setupQuery = useQuery(setupStatusQuery);
	const sessionQuery = useQuery({ ...currentSessionQuery, enabled: setupQuery.data?.isConfigured === true });
	useEffect(() => {
		if (sessionQuery.data?.isAuthenticated) {
			void queryClient.invalidateQueries({ predicate: isWorkspaceQuery });
		}
	}, [queryClient, sessionQuery.data?.isAuthenticated, sessionQuery.data?.csrfToken]);

	if (sessionQuery.data?.isAuthenticated && sessionQuery.data !== retainedSession) {
		setRetainedSession(sessionQuery.data);
	}
	const signOut = () => {
		setRetainedSession(null);
		queryClient.setQueryData(currentSessionQuery.queryKey, signedOutSession);
		notifySessionChanged();
		queryClient.removeQueries({ predicate: isWorkspaceQuery });
	};
	if (retainedSession) {
		const authenticated = sessionQuery.data?.isAuthenticated === true;
		const activeSession = authenticated ? sessionQuery.data! : { ...retainedSession, csrfToken: null };
		return (
			<>
				{authenticated && sessionQuery.isError && !isNetworkError(sessionQuery.error) ? (
					<p role="status">
						Could not check your session. {describeApiError(sessionQuery.error)}{" "}
						<button type="button" disabled={sessionQuery.isFetching} onClick={() => void sessionQuery.refetch()}>
							Retry session check
						</button>
					</p>
				) : null}
				{/* Most unsaved edits are only in memory, so an ended session hides the pages and keeps them mounted. */}
				<div hidden={!authenticated} inert={!authenticated}>
					<Suspense fallback={<p role="status">Loading page…</p>}>
						<SignedInRoutes session={activeSession} onSignedOut={signOut} />
					</Suspense>
				</div>
				{!authenticated ? <SessionExpiredScreen /> : null}
			</>
		);
	}

	if (setupQuery.isPending) {
		return (
			<AuthStatusPage message="Checking whether this server has an owner account yet." title="Checking server setup" />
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
					queryClient.setQueryData(setupStatusQuery.queryKey, { isConfigured: true });
					queryClient.removeQueries({ queryKey: currentSessionQuery.queryKey });
				}}
			/>
		);
	}

	if (sessionQuery.isPending) {
		return <AuthStatusPage message="Checking your signed-in session." title="Checking session" />;
	}

	if (sessionQuery.isError) {
		return (
			<AuthStatusPage
				error
				message={describeApiError(sessionQuery.error)}
				onRetry={() => void sessionQuery.refetch()}
				title="Session unavailable"
			/>
		);
	}

	// A signed-in session is retained and rendered above.
	return <LoginPage />;
}

export function AppRoutes() {
	return (
		<UnsavedChangesProvider>
			<ServerConnectionProvider>
				<AuthenticatedAppRoutes />
			</ServerConnectionProvider>
		</UnsavedChangesProvider>
	);
}
const router = createBrowserRouter([{ path: "*", element: <AppRoutes /> }]);
export function App() {
	return <RouterProvider router={router} />;
}
