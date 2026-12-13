import { useEffect, useId, useRef, type ReactNode } from "react";
import styles from "../pages/DevicesPage.module.css";

export function DeviceDialog({
	title,
	children,
	onClose,
	busy = false
}: {
	title: string;
	children: ReactNode;
	onClose: () => void;
	busy?: boolean;
}) {
	const ref = useRef<HTMLDialogElement>(null);
	const id = useId();
	useEffect(() => {
		const dialog = ref.current!;
		dialog.showModal();
		return () => dialog.close();
	}, []);
	return (
		<dialog
			ref={ref}
			aria-labelledby={id}
			className={styles.dialog}
			onCancel={event => {
				event.preventDefault();
				if (!busy) onClose();
			}}
		>
			<header>
				<h2 id={id}>{title}</h2>
				<button aria-label="Close" disabled={busy} onClick={onClose}>
					×
				</button>
			</header>
			{children}
		</dialog>
	);
}
