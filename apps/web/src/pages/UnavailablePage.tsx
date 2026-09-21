import styles from './UnavailablePage.module.css';

type UnavailablePageProps = {
  name: string;
  description: string;
};

export function UnavailablePage({ name, description }: UnavailablePageProps) {
  return (
    <div className={styles.page}>
      <header className={styles.pageHeader}>
        <h1>{name}</h1>
        <p>{description}</p>
      </header>

      <section className={styles.notice} aria-labelledby="unavailable-heading">
        <h2 id="unavailable-heading">{name} is not connected yet</h2>
        <p className={styles.noticeStatus}>Unavailable in this phase.</p>
        <p>
          This route is reserved for the real {name.toLowerCase()} API. There is no placeholder data
          or simulated integration here.
        </p>
      </section>
    </div>
  );
}
