import { useQuery } from "@tanstack/react-query";
import { useEffect } from "react";
import { Link } from "react-router-dom";
import { bootstrapQuery, watcherQuery } from "../api/queries";
import { ApiRequestError, describeApiError } from "../api/request";
import styles from "./SettingsPage.module.css";
export function SettingsPage({
	sessionExpiresAt,
	onLogout,
	isLoggingOut,
	onSessionExpired
}: {
	csrfToken: string | null;
	sessionExpiresAt?: string | null;
	onLogout?: () => void;
	isLoggingOut?: boolean;
	onSessionExpired?: () => void;
}) {
	const bootstrap = useQuery(bootstrapQuery);
	const watcher = useQuery(watcherQuery);
	const error = bootstrap.error ?? watcher.error;
	useEffect(() => {
		if (error instanceof ApiRequestError && error.status === 401) onSessionExpired?.();
	}, [error, onSessionExpired]);
	return (
		<div className={styles.page}>
			<header className={styles.header}>
				<div>
					<h1>Settings</h1>
					<p className={styles.subline}>Session, computers, and server status.</p>
				</div>
			</header>
			<section className={styles.card}>
				<h2>Owner session</h2>
				<p>
					Expires {sessionExpiresAt ? new Date(sessionExpiresAt).toLocaleString() : "when the server session ends"}
				</p>
				<button className={styles.secondaryButton} disabled={!onLogout || isLoggingOut} onClick={onLogout}>
					{isLoggingOut ? "Signing out..." : "Sign out"}
				</button>
			</section>
			<section className={styles.card}>
				<h2>Devices and targets</h2>
				<Link className={styles.inlineLink} to="/devices">
					Configure selections and inspect target paths
				</Link>
				<p>Target paths live in the owning computer's configuration.</p>
				<p>Local skills stay on their computer until promoted.</p>
			</section>
			{bootstrap.isPending || watcher.isPending ? (
				<p role="status" className={styles.notice}>
					Loading server settings...
				</p>
			) : null}
			{error ? (
				<p role="alert" className={styles.error}>
					{describeApiError(error)}{" "}
					<button
						className={styles.secondaryButton}
						onClick={() => void Promise.all([bootstrap.refetch(), watcher.refetch()])}
					>
						Try again
					</button>
				</p>
			) : null}
			{bootstrap.data && watcher.data ? (
				<>
					<section className={styles.card}>
						<h2>Server</h2>
						<p>Version {bootstrap.data.serverVersion}</p>
						<p>
							Manage client updates on the <Link to="/devices">Devices page</Link>.
						</p>
					</section>
					<section className={styles.card}>
						<h2>Library watcher</h2>
						<p>
							<span className={styles.statusChip}>{watcher.data.state}</span>
						</p>
						{watcher.data.message ? <p>{watcher.data.message}</p> : null}
						<p>
							Last valid scan{" "}
							{watcher.data.lastValidScanAt
								? new Date(watcher.data.lastValidScanAt).toLocaleString()
								: "None reported"}
						</p>
						{watcher.data.issues.map((issue, index) => (
							<p role="alert" className={styles.error} key={`${issue.code}-${index}`}>
								{issue.relativePath ? `${issue.relativePath}: ` : ""}
								{issue.message}
							</p>
						))}
					</section>
				</>
			) : null}
		</div>
	);
}
