import { NavLink, Outlet } from 'react-router-dom';
import styles from './AppLayout.module.css';

type AppLayoutProps = {
  isLoggingOut: boolean;
  logoutError: string | null;
  onLogout: () => void;
  connectionState?: 'connecting' | 'connected' | 'disconnected';
};

const navigation = [
  { label: 'Library', to: '/' },
  { label: 'Devices', to: '/devices' },
  { label: 'Activity', to: '/activity' },
  { label: 'Settings', to: '/settings' },
];

export function AppLayout({
  isLoggingOut,
  logoutError,
  onLogout,
  connectionState,
}: AppLayoutProps) {
  const isLive = connectionState !== 'disconnected' && connectionState !== 'connecting';
  return (
    <div className={styles.appShell}>
      <a className={styles.skipLink} href="#main-content">
        Skip to main content
      </a>

      <header className={styles.sidebar}>
        <NavLink className={styles.brand} to="/" aria-label="Skillhold home">
          <svg
            className={styles.brandMark}
            role="img"
            viewBox="0 0 32 32"
            aria-label="Skillhold mark"
          >
            <rect x="1.5" y="1.5" width="29" height="29" rx="9" fill="#FFC53D" />
            <rect
              x="1.5"
              y="1.5"
              width="29"
              height="29"
              rx="9"
              fill="none"
              stroke="#221A10"
              strokeWidth="2"
            />
            <circle cx="16" cy="11.5" r="4.5" fill="#E4571D" />
            <rect x="8" y="19" width="16" height="2.6" rx="1.3" fill="#221A10" />
            <rect x="10.5" y="23.4" width="11" height="2.2" rx="1.1" fill="#1F5C3F" />
          </svg>
          <span className={styles.brandText}>Skillhold</span>
        </NavLink>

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

        <div className={styles.sidebarFoot}>
          <p className={isLive ? styles.connectionLive : styles.connectionBusy} role="status">
            <span className={isLive ? styles.dotLive : styles.dotBusy} aria-hidden="true" />
            {isLive ? 'Live' : 'Reconnecting…'}
          </p>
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

      <div className={styles.content}>
        <main className={styles.main} id="main-content">
          {logoutError && (
            <p className={styles.logoutError} role="alert">
              {logoutError}
            </p>
          )}
          {connectionState === 'disconnected' ? (
            <p className={styles.offlineBanner} role="status">
              Reconnecting… your library is safe.{' '}
              <button
                className={styles.refreshButton}
                type="button"
                onClick={() => window.dispatchEvent(new Event('online'))}
              >
                Refresh data
              </button>
            </p>
          ) : null}
          <Outlet />
        </main>

        <footer className={styles.footer}>
          <span>Skillhold · your skills, on every machine</span>
        </footer>
      </div>
    </div>
  );
}
