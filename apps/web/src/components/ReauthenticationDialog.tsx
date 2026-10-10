import { useLayoutEffect, useRef, type ReactNode } from "react";

export function ReauthenticationDialog({ children }: { children: ReactNode }) {
	const panel = useRef<HTMLDivElement>(null);
	const returnFocus = useRef(document.activeElement);
	useLayoutEffect(() => {
		const previous = returnFocus.current;
		panel.current?.querySelector<HTMLInputElement>("input")?.focus();
		return () => {
			// React removes the dialog before it clears the background's inert attribute.
			// Restore focus after that commit so browsers can focus the editor again.
			queueMicrotask(() => {
				if (previous instanceof HTMLElement && previous.isConnected && !previous.closest("[inert]"))
					previous.focus();
			});
		};
	}, []);
	return (
		<div
			ref={panel}
			className="reauth-overlay"
			role="dialog"
			aria-modal="true"
			aria-label="Sign in again"
			onKeyDown={event => {
				if (event.key !== "Tab") return;
				const controls = Array.from(
					event.currentTarget.querySelectorAll<HTMLElement>("input:not(:disabled), button:not(:disabled), a[href]")
				);
				const first = controls[0];
				const last = controls.at(-1);
				if (event.shiftKey && document.activeElement === first) {
					event.preventDefault();
					last?.focus();
				} else if (!event.shiftKey && document.activeElement === last) {
					event.preventDefault();
					first?.focus();
				}
			}}
		>
			<div className="reauth-panel">{children}</div>
		</div>
	);
}
