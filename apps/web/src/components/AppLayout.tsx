import { NavLink, Outlet } from 'react-router-dom';
import { LiveStreamTabs } from './LiveStreamTabs';
import styles from './AppLayout.module.css';

type AppLayoutProps = {
  isLoggingOut: boolean;
  logoutError: string | null;
  onLogout: () => void;
};

const navigation = [
  { label: 'Library', to: '/' },
  { label: 'Devices', to: '/devices' },
  { label: 'Activity', to: '/activity' },
  { label: 'Settings', to: '/settings' },
];

export function AppLayout({ isLoggingOut, logoutError, onLogout }: AppLayoutProps) {
  return (
    <div className={styles.appShell}>
      <a className={styles.skipLink} href="#main-content">
        Skip to main content
      </a>

      <header className={styles.header}>
        <div className={styles.brandGroup}>
          <NavLink className={styles.brand} to="/" aria-label="Skillhold home">
            <svg
              className={styles.brandMark}
              role="img"
              viewBox="0 0 24 24"
              aria-label="Skillhold mark"
            >
              <path d="M18 4.5h-7a4 4 0 1 0 0 8h3a4 4 0 1 1 0 8H6" />
            </svg>
            <span>Skillhold</span>
          </NavLink>
          <span className={styles.context}>web console</span>
        </div>

        <div className={styles.headerActions}>
          <nav className={styles.navigation} aria-label="Primary navigation">
            {navigation.map((item) => (
              <NavLink
                className={({ isActive }) =>
                  isActive ? `${styles.navLink} ${styles.navLinkActive}` : styles.navLink
                }
                end={item.to === '/'}
                key={item.to}
                to={item.to}
              >
                {item.label}
              </NavLink>
            ))}
          </nav>
          <button
            className={styles.logoutButton}
            disabled={isLoggingOut}
            type="button"
            onClick={onLogout}
          >
            {isLoggingOut ? 'Signing out…' : 'Sign out'}
          </button>
        </div>
      </header>

      <LiveStreamTabs />

      <main className={styles.main} id="main-content">
        {logoutError && (
          <p className={styles.logoutError} role="alert">
            {logoutError}
          </p>
        )}
        <Outlet />
      </main>

      <footer className={styles.footer}>
        <span>Local-first control plane</span>
        <span className={styles.footerDivider} aria-hidden="true">
          /
        </span>
        <span>Server data only</span>
      </footer>
    </div>
  );
}
