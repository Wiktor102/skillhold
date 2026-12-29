import { useLayoutEffect, useRef } from "react";
import { LoginPage } from "../pages/LoginPage";

/**
 * The full-screen login shown when a session ends, while the signed-in pages stay mounted behind it. It is a modal
 * dialog so that it opens above any dialog left open there, which would otherwise block the password field.
 */
export function SessionExpiredScreen() {
	const ref = useRef<HTMLDialogElement>(null);
	const returnFocus = useRef(document.activeElement);
	useLayoutEffect(() => {
		const dialog = ref.current!;
		const previous = returnFocus.current;
		dialog.showModal();
		// The password field's autoFocus ran while the dialog was still closed.
		dialog.querySelector("input")?.focus();
		return () => {
			dialog.close();
			// The pages behind are still inert until React finishes this update.
			queueMicrotask(() => {
				if (previous instanceof HTMLElement && previous.isConnected) previous.focus();
			});
		};
	}, []);
	return (
		<dialog
			ref={ref}
			className="session-expired"
			aria-label="Session expired"
			onCancel={event => event.preventDefault()}
			// Browsers close the dialog on a repeated Escape even when the cancel event was prevented.
			onClose={event => {
				if (!event.currentTarget.open) event.currentTarget.showModal();
			}}
		>
			<LoginPage sessionExpired />
		</dialog>
	);
}
