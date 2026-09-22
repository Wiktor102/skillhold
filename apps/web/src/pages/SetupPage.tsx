import { useMutation } from '@tanstack/react-query';
import { useState, type FormEvent } from 'react';
import { describeApiError } from '../api/request';
import { setupAccount } from '../api/auth';
import styles from './AuthPage.module.css';

type SetupPageProps = {
  onComplete: () => void;
};

export function SetupPage({ onComplete }: SetupPageProps) {
  const [bootstrapSecret, setBootstrapSecret] = useState('');
  const [password, setPassword] = useState('');
  const setupMutation = useMutation({
    mutationFn: () => setupAccount(bootstrapSecret, password),
    onSuccess: onComplete,
  });

  function handleSubmit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    setupMutation.mutate();
  }

  return (
    <main className={styles.page}>
      <header className={styles.pageHeader}>
        <h1>Set up Skills Sync</h1>
        <p>
          Create the single owner account for this server. The bootstrap secret comes from the
          server operator.
        </p>
      </header>

      <section className={styles.formPanel} aria-labelledby="setup-form-heading">
        <h2 className="visually-hidden" id="setup-form-heading">
          Create owner account
        </h2>
        <form className={styles.form} onSubmit={handleSubmit}>
          <div className={styles.field}>
            <label htmlFor="bootstrap-secret">Bootstrap secret</label>
            <input
              autoComplete="off"
              id="bootstrap-secret"
              name="bootstrapSecret"
              required
              type="password"
              value={bootstrapSecret}
              onChange={(event) => setBootstrapSecret(event.target.value)}
            />
            <p className={styles.fieldHint}>This is used once to claim the unconfigured server.</p>
          </div>

          <div className={styles.field}>
            <label htmlFor="setup-password">Owner password</label>
            <input
              autoComplete="new-password"
              id="setup-password"
              name="password"
              required
              type="password"
              value={password}
              onChange={(event) => setPassword(event.target.value)}
            />
          </div>

          {setupMutation.isError && (
            <p className={styles.error} role="alert">
              {describeApiError(setupMutation.error)}
            </p>
          )}

          <div className={styles.actions}>
            <button
              className={styles.primaryButton}
              disabled={setupMutation.isPending}
              type="submit"
            >
              {setupMutation.isPending ? 'Creating account…' : 'Create account'}
            </button>
          </div>
        </form>
      </section>
    </main>
  );
}
