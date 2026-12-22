import { useId, useLayoutEffect, useRef, type ReactNode, type RefObject } from "react";
import styles from "./Dialog.module.css";

export function Dialog({
	title,
	children,
	onClose,
	busy = false,
	initialFocus
}: {
	title: string;
	children: ReactNode;
	onClose: () => void;
	busy?: boolean;
	initialFocus?: RefObject<HTMLElement | null>;
}) {
	const ref = useRef<HTMLDialogElement>(null);
	const id = useId();
	// Closing before React removes the dialog lets the browser return focus to the button that opened it.
	useLayoutEffect(() => {
		const dialog = ref.current!;
		dialog.showModal();
		initialFocus?.current?.focus();
		return () => dialog.close();
	}, [initialFocus]);
	return (
		<dialog
			ref={ref}
			aria-labelledby={id}
			className={styles.dialog}
			onCancel={event => {
				// Dismissing a file picker inside the dialog also sends a cancel event.
				if (event.target !== event.currentTarget) return;
				event.preventDefault();
				if (!busy) onClose();
			}}
			onClose={event => {
				// Browsers close the dialog on a repeated Escape even when the cancel event was prevented.
				if (event.currentTarget.open) return;
				if (busy) event.currentTarget.showModal();
				else onClose();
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
