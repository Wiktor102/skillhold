import { useServerConnection } from "../hooks/useServerConnection";
import { NavLink, Outlet } from "react-router-dom";
import styles from "./AppLayout.module.css";
import { developmentIdentity, useDevelopment } from "../hooks/useDevelopment";

type AppLayoutProps = {
	isLoggingOut: boolean;
	logoutError: string | null;
	onLogout: () => void;
	connectionState?: "connecting" | "connected" | "disconnected";
};

const navigation = [
	{ label: "Library", to: "/" },
	{ label: "Devices", to: "/devices" },
	{ label: "Activity", to: "/activity" },
	{ label: "Settings", to: "/settings" }
];

export function AppLayout({ isLoggingOut, logoutError, onLogout, connectionState }: AppLayoutProps) {
	const { isUnavailable, isRetrying, isRestored, retry } = useServerConnection();
	const { isDevelopment, packages } = useDevelopment();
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
								isActive ? `${styles.navLink} ${styles.navLinkActive}` : styles.navLink
							}
							end={item.to === "/"}
							key={item.to}
							to={item.to}
						>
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
							{isLoggingOut ? "Signing out…" : "Sign out"}
						</button>
					</div>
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
