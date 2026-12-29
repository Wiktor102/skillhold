import { useServerConnection } from "../hooks/useServerConnection";
import { useQuery } from "@tanstack/react-query";
import { matchPath, NavLink, Outlet, useLocation } from "react-router-dom";
import { bootstrapQuery } from "../api/queries";
import styles from "./AppLayout.module.css";
import { developmentIdentity, useDevelopment } from "../hooks/useDevelopment";

type AppLayoutProps = {
	isLoggingOut: boolean;
	logoutError: string | null;
	onLogout: () => void;
	connectionState?: "connecting" | "connected" | "disconnected";
};

const navigation = [
	{
		label: "Library",
		to: "/",
		icon: <path d="M3.5 4.5h4v15h-4zM7.5 4.5h4v15h-4zM12 6l4-1.3 4.5 13.5-4 1.3z" />
	},
	{
		label: "Devices",
		to: "/devices",
		icon: (
			<>
				<rect x="3" y="4.5" width="18" height="12" rx="2" />
				<path d="M12 16.5v3.5m-4 0h8" />
			</>
		)
	},
	{ label: "Activity", to: "/activity", icon: <path d="M2.5 12h4l3-6.5 4.5 13 3-6.5h4.5" /> },
	{ label: "Updates", to: "/updates", icon: <path d="M12 3v12m-5-5 5 5 5-5M4 15v4a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2v-4" /> }
];

export function AppLayout({ isLoggingOut, logoutError, onLogout, connectionState }: AppLayoutProps) {
	const { isUnavailable, isRetrying, isRestored, retry } = useServerConnection();
	const { isDevelopment, packages } = useDevelopment();
	const serverVersion = useQuery(bootstrapQuery).data?.serverVersion;
	const { pathname } = useLocation();
	// Every skill page, shared or on one computer, belongs to the Library.
	const onSkillPage = ["/skills/:skillId", "/devices/:deviceId/local/:skillId"].some(path => matchPath(path, pathname));
	const isLive = !isUnavailable && connectionState !== "disconnected" && connectionState !== "connecting";
	return (
		<div className={styles.appShell}>
			<a className={styles.skipLink} href="#main-content">
				Skip to main content
			</a>

			<header className={styles.sidebar}>
				<div className={styles.brand}>
					<span className={styles.brandMark} role="img" aria-label="Skillhold mark" />
					<span className={styles.brandText}>Skillhold</span>
				</div>

				<nav className={styles.navigation} aria-label="Primary navigation">
					{navigation.map(item => (
						<NavLink
							className={({ isActive }) =>
								isActive || (onSkillPage && item.to === "/")
									? `${styles.navLink} ${styles.navLinkActive}`
									: styles.navLink
							}
							end={item.to === "/" || item.to === "/devices"}
							key={item.to}
							to={item.to}
						>
							<svg className={styles.sidebarIcon} aria-hidden="true" focusable="false" viewBox="0 0 24 24">
								{item.icon}
							</svg>
							{item.label}
						</NavLink>
					))}
				</nav>

				<div className={styles.sidebarFoot}>
					<div className={styles.sidebarStatus}>
						<p className={isLive ? styles.connectionLive : styles.connectionBusy}>
							<span className={isLive ? styles.dotLive : styles.dotBusy} aria-hidden="true" />
							{isLive ? "Live" : "Reconnecting…"}
						</p>
						{isDevelopment ? (
							<NavLink
								className={styles.devPill}
								to="/devices"
								title={packages.data ? developmentIdentity(packages.data) : "Development server"}
							>
								DEV
							</NavLink>
						) : null}
					</div>
					<div className={styles.signOutGroup}>
						<button
							className={styles.logoutButton}
							disabled={isLoggingOut || isUnavailable}
							type="button"
							onClick={onLogout}
						>
							<svg className={styles.sidebarIcon} aria-hidden="true" focusable="false" viewBox="0 0 24 24">
								<path d="M10 4H5a1 1 0 0 0-1 1v14a1 1 0 0 0 1 1h5m3-12 4 4-4 4m-5-4h9" />
							</svg>
							<span className={styles.logoutLabel}>{isLoggingOut ? "Signing out…" : "Sign out"}</span>
						</button>
					</div>
					{serverVersion ? <p className={styles.serverVersion}>Version {serverVersion}</p> : null}
				</div>
			</header>

			<div className={styles.content}>
				<main className={styles.main} id="main-content">
					{logoutError && (
						<p className={styles.logoutError} role="alert">
							{logoutError}
						</p>
					)}
					{isUnavailable || connectionState === "disconnected" || isRestored ? (
						<p className={styles.offlineBanner} role="status">
							{isUnavailable
								? "Connection lost. Reconnecting… Showing the last available data."
								: connectionState === "disconnected"
									? "Live updates interrupted. Reconnecting…"
									: "Connection restored."}
							{isUnavailable ? (
								<button
									className={styles.refreshButton}
									type="button"
									disabled={isRetrying}
									aria-busy={isRetrying}
									onClick={retry}
								>
									Retry now
								</button>
							) : null}
						</p>
					) : null}
					<Outlet />
				</main>
			</div>
		</div>
	);
}
