import { Link } from 'react-router-dom';
import styles from './UnavailablePage.module.css';

export function NotFoundPage() {
  return (
    <div className={styles.page}>
      <header className={styles.pageHeader}>
        <h1>Page not found</h1>
        <p>The requested route does not exist in this web console.</p>
      </header>
      <section className={styles.notice} aria-labelledby="not-found-heading">
        <h2 id="not-found-heading">Return to the library</h2>
        <p>
          <Link to="/">Open Library</Link>
        </p>
      </section>
    </div>
  );
}
