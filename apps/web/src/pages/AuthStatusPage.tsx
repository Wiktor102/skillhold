import styles from './AuthPage.module.css';

type AuthStatusPageProps = {
  title: string;
  message: string;
  error?: boolean;
  onRetry?: () => void;
};

export function AuthStatusPage({ title, message, error = false, onRetry }: AuthStatusPageProps) {
  return (
    <main className={styles.page}>
      <header className={styles.pageHeader}>
        <h1>Skills Sync</h1>
      </header>
      <section
        className={styles.statusPanel}
        aria-busy={!error}
        aria-live="polite"
        aria-labelledby="auth-status-heading"
        role={error ? 'alert' : 'status'}
      >
        <h2 id="auth-status-heading">{title}</h2>
        <p>{message}</p>
        {onRetry && (
          <button className={styles.secondaryButton} type="button" onClick={onRetry}>
            Try again
          </button>
        )}
      </section>
    </main>
  );
}
