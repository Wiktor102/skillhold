import { useQueryClient } from "@tanstack/react-query";
import type { HubConnection } from "@microsoft/signalr";
import { useEffect, useState } from "react";
import { currentSessionQuery, isLiveQuery } from "../api/queries";

/** Refreshes the page when the server announces a change, and after the live connection was away. */
export function useDashboardEvents() {
	const queryClient = useQueryClient();
	const [state, setState] = useState<"connecting" | "connected" | "disconnected">("connecting");
	useEffect(() => {
		let disposed = false;
		let connection: HubConnection | undefined;
		let retryTimer: ReturnType<typeof setTimeout> | undefined;
		let refreshTimer: ReturnType<typeof setTimeout> | undefined;
		const refresh = () => void queryClient.invalidateQueries({ predicate: isLiveQuery }, { cancelRefetch: false });
		const scheduleRefresh = () => {
			refreshTimer ??= setTimeout(() => {
				refreshTimer = undefined;
				refresh();
			}, 150);
		};
		const report = (connected: boolean) => {
			if (disposed) return;
			setState(connected ? "connected" : "disconnected");
			// Losing the connection can mean the session ended.
			void queryClient.invalidateQueries({ queryKey: currentSessionQuery.queryKey }, { cancelRefetch: false });
			// Events sent while disconnected are gone.
			if (connected) refresh();
		};
		// The event client is loaded only after authentication.
		void import("@microsoft/signalr")
			.then(({ HubConnectionBuilder, LogLevel }) => {
				if (disposed) return;
				const hub = new HubConnectionBuilder()
					.withUrl("/hubs/dashboard")
					.withAutomaticReconnect({ nextRetryDelayInMilliseconds: () => 5000 })
					.configureLogging(LogLevel.None)
					.build();
				connection = hub;
				for (const event of ["LibraryChanged", "DeploymentChanged", "AuthorityChanged"])
					hub.on(event, scheduleRefresh);
				hub.onreconnecting(() => report(false));
				hub.onreconnected(() => report(true));
				// Automatic reconnection only covers a connection that started once.
				const start = async () => {
					try {
						await hub.start();
						if (disposed) await hub.stop();
						else report(true);
					} catch {
						if (disposed) return;
						report(false);
						retryTimer = setTimeout(() => void start(), 5000);
					}
				};
				void start();
			})
			.catch(() => {
				if (!disposed) setState("disconnected");
			});
		return () => {
			disposed = true;
			clearTimeout(retryTimer);
			clearTimeout(refreshTimer);
			void connection?.stop();
		};
	}, [queryClient]);
	return state;
}
