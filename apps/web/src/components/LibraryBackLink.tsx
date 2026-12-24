import { Link, useLocation } from "react-router-dom";
import styles from "./LibraryBackLink.module.css";

export function LibraryBackLink() {
	const search: unknown = useLocation().state?.librarySearch;
	return (
		<Link
			to={{ pathname: "/", search: typeof search === "string" && search ? `?${search}` : "" }}
			className={styles.link}
			aria-label="Back to Library"
		>
			<svg
				className={styles.icon}
				viewBox="0 0 16 16"
				fill="none"
				stroke="currentColor"
				strokeWidth="1.75"
				strokeLinecap="round"
				strokeLinejoin="round"
				aria-hidden="true"
				focusable="false"
			>
				<path d="M13 8H3m0 0 4 4M3 8l4-4" />
			</svg>
			Library
		</Link>
	);
}
