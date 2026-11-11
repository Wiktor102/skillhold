import { useCallback, useEffect, useRef, useState, type ReactNode } from "react";
import { useQueryClient } from "@tanstack/react-query";
import { serverTransportEvent } from "../api/request";
import { dashboardQueryAffected } from "../hooks/useDashboardEvents";
import { ConnectionContext } from "../hooks/useServerConnection";

export function ServerConnectionProvider({ children }: { children: ReactNode }) {
	const client = useQueryClient();
	const [isUnavailable, setUnavailable] = useState(() => !navigator.onLine);
	const [isRetrying, setRetrying] = useState(false);
	const [isRestored, setRestored] = useState(false);
	const probing = useRef(false);
	const unavailable = useRef(isUnavailable);
	const mounted = useRef(false);
	const retry = useCallback(async () => {
		if (probing.current) return;
		probing.current = true;
		setRetrying(true);
		try {
			// Use the app's session query so an expired session remains authoritative.
			await client.refetchQueries({ queryKey: ["auth-session"], exact: true }, { cancelRefetch: false });
		} finally {
			probing.current = false;
			if (mounted.current) setRetrying(false);
		}
	}, [client]);
	useEffect(() => {
		mounted.current = true;
		const transport = (event: Event) => {
			const { reachable, sessionCheck } = (event as CustomEvent<{ reachable: boolean; sessionCheck: boolean }>).detail;
			if (reachable && !navigator.onLine) return;
			const previous = unavailable.current;
			// Recover through a session probe, rather than letting concurrent metadata
			// responses repeatedly refresh one another during a partial outage.
			if (reachable && previous && !sessionCheck) return;
			unavailable.current = !reachable;
			setUnavailable(!reachable);
			if (!reachable) setRestored(false);
			if (reachable && previous) {
				setRestored(true);
				void client.invalidateQueries({ queryKey: ["auth-session"], exact: true }, { cancelRefetch: false });
				void client.invalidateQueries(
					{
						predicate: query =>
							dashboardQueryAffected(query.queryKey) ||
							// A failed first load still needs recovery, even for an immutable snapshot.
							(query.state.data === undefined &&
								query.state.status === "error" &&
								query.queryKey[0] !== "auth-session" &&
								query.queryKey[0] !== "setup-status")
					},
					{ cancelRefetch: false }
				);
			}
		};
		const offline = () => {
			unavailable.current = true;
			setUnavailable(true);
			setRestored(false);
		};
		const online = () => {
			void retry();
		};
		window.addEventListener(serverTransportEvent, transport);
		window.addEventListener("offline", offline);
		window.addEventListener("online", online);
		return () => {
			mounted.current = false;
			window.removeEventListener(serverTransportEvent, transport);
			window.removeEventListener("offline", offline);
			window.removeEventListener("online", online);
		};
	}, [client, retry]);
	useEffect(() => {
		if (!isUnavailable) return;
		const timer = window.setInterval(() => {
			void retry();
		}, 5000);
		return () => window.clearInterval(timer);
	}, [isUnavailable, retry]);
	useEffect(() => {
		if (!isRestored) return;
		const timer = window.setTimeout(() => setRestored(false), 3000);
		return () => window.clearTimeout(timer);
	}, [isRestored]);
	return (
		<ConnectionContext.Provider value={{ isUnavailable, isRetrying, isRestored, retry }}>
			{children}
		</ConnectionContext.Provider>
	);
}
