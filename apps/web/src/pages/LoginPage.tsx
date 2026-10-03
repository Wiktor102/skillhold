import { useMutation } from '@tanstack/react-query';
import { useState, type FormEvent } from 'react';
import { login } from '../api/auth';
import { describeApiError } from '../api/request';
import styles from './AuthPage.module.css';
import { notifySessionChanged } from '../api/sessionEvents';

type LoginPageProps = {
  onComplete: () => void;
};

export function LoginPage({ onComplete }: LoginPageProps) {
  const [password, setPassword] = useState('');
  const loginMutation = useMutation({
    mutationFn: () => login(password),
    onSuccess: () => {
      notifySessionChanged();
      onComplete();
    },
  });

  function handleSubmit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    loginMutation.mutate();
  }

  return (
    <main className={styles.page}>
      <header className={styles.pageHeader}>
        <h1>Sign in to Skillhold</h1>
        <p>Use the owner password to manage this server and approve enrolled devices.</p>
      </header>

      <section className={styles.formPanel} aria-labelledby="login-form-heading">
        <h2 className="visually-hidden" id="login-form-heading">
          Owner sign in
        </h2>
        <form className={styles.form} onSubmit={handleSubmit}>
          <div className={styles.field}>
            <label htmlFor="login-password">Owner password</label>
            <input
              autoComplete="current-password"
              autoFocus
              id="login-password"
              name="password"
              required
              type="password"
              value={password}
              onChange={(event) => setPassword(event.target.value)}
            />
          </div>

          {loginMutation.isError && (
            <p className={styles.error} role="alert">
              {describeApiError(loginMutation.error)}
            </p>
          )}

          <div className={styles.actions}>
            <button
              className={styles.primaryButton}
              disabled={loginMutation.isPending}
              type="submit"
            >
              {loginMutation.isPending ? 'Signing in…' : 'Sign in'}
            </button>
          </div>
        </form>
      </section>
    </main>
  );
}
