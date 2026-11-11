import { useQueryClient } from "@tanstack/react-query";
import { useEffect, useState } from "react";

export function dashboardQueryAffected(queryKey: readonly unknown[]): boolean {
	// Revision-addressed snapshots and their hash calculations are immutable.
	return (
		queryKey[0] !== "auth-session" &&
		queryKey[0] !== "setup-status" &&
		queryKey[0] !== "snapshot-hashes" &&
		!(queryKey[0] === "library" && queryKey[2] === "snapshot" && typeof queryKey[3] === "string")
	);
}

export function useDashboardEvents() {
	const queryClient = useQueryClient();
	const [state, setState] = useState<"connecting" | "connected" | "disconnected">("connecting");
	useEffect(() => {
		let disposed = false;
		let stop: (() => Promise<void>) | undefined;
		let retry: ReturnType<typeof setTimeout> | undefined;
		const refresh = () => {
			if (disposed) return;
			void queryClient.invalidateQueries(
				{
					predicate: query => dashboardQueryAffected(query.queryKey)
				},
				{ cancelRefetch: false }
			);
		};
		const refreshSession = () => {
			if (!disposed) void queryClient.invalidateQueries({ queryKey: ["auth-session"] }, { cancelRefetch: false });
		};
		const refreshAfterRecovery = () => {
			refreshSession();
			refresh();
		};
		// The event client is loaded only after authentication.
		void import("@microsoft/signalr")
			.then(({ HubConnectionBuilder, LogLevel }) => {
				if (disposed) return;
				const connection = new HubConnectionBuilder()
					.withUrl("/hubs/dashboard")
					.withAutomaticReconnect({ nextRetryDelayInMilliseconds: () => 5000 })
					.configureLogging(LogLevel.None)
					.build();
				stop = () => connection.stop();
				let refreshTimer: ReturnType<typeof setTimeout> | undefined;
				const scheduleRefresh = () => {
					if (refreshTimer) return;
					refreshTimer = setTimeout(() => {
						refreshTimer = undefined;
						refresh();
					}, 150);
				};
				for (const event of ["LibraryChanged", "DeploymentChanged", "AuthorityChanged"])
					connection.on(event, scheduleRefresh);
				connection.onreconnecting(() => {
					if (!disposed) {
						setState("disconnected");
						refreshSession();
					}
				});
				connection.onreconnected(() => {
					if (!disposed) {
						setState("connected");
						refreshAfterRecovery();
					}
				});
				const start = async () => {
					try {
						await connection.start();
						if (disposed) {
							await connection.stop();
							return;
						}
						setState("connected");
						refreshAfterRecovery();
					} catch {
						if (!disposed) {
							setState("disconnected");
							refreshSession();
							retry = setTimeout(() => void start(), 5000);
						}
					}
				};
				void start();
				const previousStop = stop;
				stop = async () => {
					if (refreshTimer) clearTimeout(refreshTimer);
					await previousStop();
				};
			})
			.catch(() => {
				if (!disposed) setState("disconnected");
			});
		const reconnect = () => refreshAfterRecovery();
		window.addEventListener("online", reconnect);
		return () => {
			disposed = true;
			if (retry) clearTimeout(retry);
			window.removeEventListener("online", reconnect);
			void stop?.();
		};
	}, [queryClient]);
	return state;
}
